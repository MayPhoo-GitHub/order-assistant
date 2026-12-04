using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Microsoft.Extensions.Options;
using Sdk = Anthropic.Models.Messages;

namespace OrderAssistant.Api.Ai;

public sealed class ClaudeOptions
{
    /// <summary>Anthropic API key. Falls back to the ANTHROPIC_API_KEY environment variable.</summary>
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "claude-haiku-5-5";
    public int MaxTokens { get; set; } = 4096;
    /// <summary>low | medium | high. Empty uses the model's default.</summary>
    public string? Effort { get; set; } = "low";
    public int MaxRetries { get; set; } = 3;
    public int TimeoutSeconds { get; set; } = 60;
    /// <summary>USD per million tokens, used only to log and show an estimated cost.</summary>
    public decimal InputPricePerMTok { get; set; } = 0.10m;
    public decimal OutputPricePerMTok { get; set; } = 0.50m;

    public decimal EstimateCost(TokenUsage u) =>
        (u.InputTokens + u.CacheWriteTokens * 1.25m + u.CacheReadTokens * 0.1m) * InputPricePerMTok / 1_000_000m
        + u.OutputTokens * OutputPricePerMTok / 1_000_000m;
}

/// <summary>
/// <see cref="IChatModel"/> on top of the official Anthropic C# SDK. The SDK handles retries
/// (429, 5xx, overloaded) and typed errors; this class only maps between the SDK's types and the
/// small provider-neutral types the tool loop uses.
/// </summary>
public sealed class ClaudeChatModel : IChatModel
{
    private readonly ClaudeOptions _options;
    private readonly AnthropicClient? _client;

    public ClaudeChatModel(IOptions<ClaudeOptions> options)
    {
        _options = options.Value;
        var key = string.IsNullOrWhiteSpace(_options.ApiKey)
            ? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY")
            : _options.ApiKey;
        if (!string.IsNullOrWhiteSpace(key))
        {
            _client = new AnthropicClient
            {
                ApiKey = key,
                MaxRetries = _options.MaxRetries,
                Timeout = TimeSpan.FromSeconds(_options.TimeoutSeconds),
            };
        }
    }

    public async Task<ModelReply> CompleteAsync(
        string systemPrompt,
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools,
        CancellationToken cancellationToken = default)
    {
        if (_client is null)
            throw new ModelNotConfiguredException(
                "No Anthropic API key configured. Set it with: dotnet user-secrets set \"Claude:ApiKey\" \"<your key>\" (or the ANTHROPIC_API_KEY environment variable).");

        var parameters = BuildRequest(_options, systemPrompt, messages, tools);
        try
        {
            var response = await _client.Messages.Create(parameters, cancellationToken);
            return FromSdk(response);
        }
        catch (AnthropicException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ModelUnavailableException($"Claude request failed: {ex.Message}", ex);
        }
    }

    internal static Sdk.MessageCreateParams BuildRequest(
        ClaudeOptions options, string systemPrompt, IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolDefinition> tools)
    {
        var sdkTools = tools.Select(ToSdkTool).ToList();
        return new Sdk.MessageCreateParams
        {
            Model = options.Model,
            MaxTokens = options.MaxTokens,
            // Tools and system prompt never change within a day, so they form a cacheable prefix.
            System = new List<Sdk.TextBlockParam>
            {
                new() { Text = systemPrompt, CacheControl = new Sdk.CacheControlEphemeral() },
            },
            Tools = sdkTools,
            Messages = messages.Select(ToSdkMessage).ToList(),
            OutputConfig = string.IsNullOrWhiteSpace(options.Effort)
                ? null
                : new Sdk.OutputConfig { Effort = ParseEffort(options.Effort) },
        };
    }

    private static Sdk.Effort ParseEffort(string value) => value.Trim().ToLowerInvariant() switch
    {
        "low" => Sdk.Effort.Low,
        "medium" => Sdk.Effort.Medium,
        "high" => Sdk.Effort.High,
        "max" => Sdk.Effort.Max,
        _ => throw new InvalidOperationException($"Unknown Claude:Effort '{value}'. Use low, medium, high or max."),
    };

    private static Sdk.ToolUnion ToSdkTool(ToolDefinition tool)
    {
        var properties = new Dictionary<string, JsonElement>();
        if (tool.InputSchema["properties"] is System.Text.Json.Nodes.JsonObject props)
            foreach (var (name, schema) in props)
                properties[name] = JsonSerializer.SerializeToElement(schema);

        var required = tool.InputSchema["required"]?.AsArray().Select(n => n!.GetValue<string>()).ToList() ?? [];

        return new Sdk.Tool
        {
            Name = tool.Name,
            Description = tool.Description,
            InputSchema = new() { Properties = properties, Required = required },
        };
    }

    internal static Sdk.MessageParam ToSdkMessage(ChatMessage message)
    {
        var blocks = message.Content.Select(ToSdkBlock).ToList();
        return message.Role == Role.User
            ? new Sdk.UserMessageParam { Content = blocks }
            : new Sdk.AssistantMessageParam { Content = blocks };
    }

    private static Sdk.ContentBlockParam ToSdkBlock(ContentBlock block) => block switch
    {
        TextBlock t => new Sdk.TextBlockParam { Text = t.Text },
        ThinkingBlock t => new Sdk.ThinkingBlockParam { Thinking = t.Thinking, Signature = t.Signature },
        RedactedThinkingBlock r => new Sdk.RedactedThinkingBlockParam { Data = r.Data },
        ToolUseBlock u => new Sdk.ToolUseBlockParam { ID = u.Id, Name = u.Name, Input = ToDictionary(u.Input) },
        ToolResultBlock r => new Sdk.ToolResultBlockParam { ToolUseID = r.ToolUseId, Content = r.Content, IsError = r.IsError },
        _ => throw new NotSupportedException(block.GetType().Name),
    };

    internal static ModelReply FromSdk(Sdk.Message response)
    {
        var blocks = new List<ContentBlock>();
        foreach (var block in response.Content)
        {
            if (block.TryPickText(out var text)) blocks.Add(new TextBlock(text.Text));
            else if (block.TryPickThinking(out var thinking)) blocks.Add(new ThinkingBlock(thinking.Thinking, thinking.Signature));
            else if (block.TryPickRedactedThinking(out var redacted)) blocks.Add(new RedactedThinkingBlock(redacted.Data));
            else if (block.TryPickToolUse(out var toolUse))
                blocks.Add(new ToolUseBlock(toolUse.ID, toolUse.Name, JsonSerializer.SerializeToElement(toolUse.Input)));
        }

        var u = response.Usage;
        var usage = new TokenUsage(u.InputTokens, u.OutputTokens, u.CacheReadInputTokens ?? 0, u.CacheCreationInputTokens ?? 0);
        return new ModelReply(blocks, response.StopReason?.Raw() ?? "", usage);
    }

    private static Dictionary<string, JsonElement> ToDictionary(JsonElement input) =>
        input.ValueKind == JsonValueKind.Object
            ? input.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone())
            : [];
}
