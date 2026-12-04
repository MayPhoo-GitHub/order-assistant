using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrderAssistant.Api.Ai;
using OrderAssistant.Api.Data;
using OrderAssistant.Api.Reconciliation;
using OrderAssistant.Api.Tools;

namespace OrderAssistant.Tests;

/// <summary>A clock frozen at 8:00 pm Dubai time so tests don't depend on when they run.</summary>
public sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public static readonly DateTimeOffset Evening = new(2026, 12, 5, 20, 0, 0, TimeSpan.FromHours(4));
    public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
}

/// <summary>Plays back scripted model replies and records what the service sent.</summary>
public sealed class FakeChatModel(params ModelReply[] replies) : IChatModel
{
    private readonly Queue<ModelReply> _replies = new(replies);
    public List<IReadOnlyList<ChatMessage>> Calls { get; } = [];
    public List<string> SystemPrompts { get; } = [];

    public Task<ModelReply> CompleteAsync(string systemPrompt, IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ToolDefinition> tools, CancellationToken cancellationToken = default)
    {
        Calls.Add(messages.ToList());
        SystemPrompts.Add(systemPrompt);
        return Task.FromResult(_replies.Dequeue());
    }

    public static readonly TokenUsage SomeUsage = new(1000, 100, 400);

    public static ModelReply Text(string text) => new([new TextBlock(text)], StopReasons.EndTurn, SomeUsage);

    public static ModelReply Tool(string id, string name, object input) =>
        new([new ToolUseBlock(id, name, JsonSerializer.SerializeToElement(input))], StopReasons.ToolUse, SomeUsage);

    public static ModelReply Tools(params (string Id, string Name, object Input)[] calls) =>
        new(calls.Select(c => (ContentBlock)new ToolUseBlock(c.Id, c.Name, JsonSerializer.SerializeToElement(c.Input))).ToList(),
            StopReasons.ToolUse, SomeUsage);
}

public static class Build
{
    public static TimeProvider Clock => new FixedClock(FixedClock.Evening);
    public static IOrderStore Store => new InMemoryOrderStore(Clock);
    public static Reconciler Reconciler => new(Store);
    public static OrderTools Tools { get { var s = Store; return new(s, new Reconciler(s), Clock); } }
    public static JsonElement Input(object o) => JsonSerializer.SerializeToElement(o);

    public static AssistantService Assistant(IChatModel model) =>
        new(model, Tools, Clock, Options.Create(new ClaudeOptions()), NullLogger<AssistantService>.Instance);

    /// <summary>Dates as the sample data sees them (Dubai time).</summary>
    public static DateOnly Today => DateOnly.FromDateTime(FixedClock.Evening.DateTime);
    public static DateOnly Yesterday => Today.AddDays(-1);
}
