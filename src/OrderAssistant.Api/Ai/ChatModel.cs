using System.Text.Json;
using System.Text.Json.Nodes;

namespace OrderAssistant.Api.Ai;

public record ToolDefinition(string Name, string Description, JsonObject InputSchema);

public abstract record ContentBlock;
public sealed record TextBlock(string Text) : ContentBlock;
public sealed record ToolUseBlock(string Id, string Name, JsonElement Input) : ContentBlock;
public sealed record ToolResultBlock(string ToolUseId, string Content, bool IsError = false) : ContentBlock;

/// <summary>
/// The model's reasoning. In a tool loop it must go back to the API unchanged (with its signature)
/// together with the tool call it led to, or the next request is rejected.
/// </summary>
public sealed record ThinkingBlock(string Thinking, string Signature) : ContentBlock;
public sealed record RedactedThinkingBlock(string Data) : ContentBlock;

public enum Role { User, Assistant }

public sealed record ChatMessage(Role Role, IReadOnlyList<ContentBlock> Content)
{
    public static ChatMessage User(string text) => new(Role.User, [new TextBlock(text)]);
    public static ChatMessage Assistant(string text) => new(Role.Assistant, [new TextBlock(text)]);
}

public sealed record TokenUsage(long InputTokens, long OutputTokens, long CacheReadTokens = 0, long CacheWriteTokens = 0)
{
    public static readonly TokenUsage Zero = new(0, 0);

    public static TokenUsage operator +(TokenUsage a, TokenUsage b) => new(
        a.InputTokens + b.InputTokens,
        a.OutputTokens + b.OutputTokens,
        a.CacheReadTokens + b.CacheReadTokens,
        a.CacheWriteTokens + b.CacheWriteTokens);
}

public static class StopReasons
{
    public const string EndTurn = "end_turn";
    public const string ToolUse = "tool_use";
    public const string MaxTokens = "max_tokens";
    public const string Refusal = "refusal";
}

public sealed record ModelReply(IReadOnlyList<ContentBlock> Content, string StopReason, TokenUsage? Usage = null)
{
    public bool WantsTools => StopReason == StopReasons.ToolUse && Content.OfType<ToolUseBlock>().Any();

    public string Text => string.Join("\n", Content.OfType<TextBlock>().Select(t => t.Text)).Trim();
}

/// <summary>Any large language model that supports tool calling. Claude in production, a fake in tests.</summary>
public interface IChatModel
{
    Task<ModelReply> CompleteAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        CancellationToken cancellationToken = default);
}

/// <summary>No API key is configured.</summary>
public sealed class ModelNotConfiguredException(string message) : Exception(message);

/// <summary>The AI provider failed after retries (network, rate limit, outage).</summary>
public sealed class ModelUnavailableException(string message, Exception inner) : Exception(message, inner);
