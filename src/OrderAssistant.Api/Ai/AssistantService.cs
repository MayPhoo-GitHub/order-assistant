using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.Options;
using OrderAssistant.Api.Data;
using OrderAssistant.Api.Tools;

namespace OrderAssistant.Api.Ai;

public record ToolCallTrace(string Id, string Name, JsonElement Input, string Result, bool IsError);

public record AssistantAnswer(
    string Reply,
    IReadOnlyList<ToolCallTrace> ToolCalls,
    TokenUsage Usage,
    decimal EstimatedCostUsd,
    int ModelCalls,
    long ElapsedMs);

/// <summary>Progress of one question, so the UI can show the agent working in real time.</summary>
public abstract record AgentEvent;
public sealed record ToolStarted(string Id, string Name, string Label, JsonElement Input) : AgentEvent;
public sealed record ToolFinished(string Id, string Name, bool IsError) : AgentEvent;
public sealed record AnswerReady(AssistantAnswer Answer) : AgentEvent;

/// <summary>
/// The agent loop: send the conversation to the model, run any tools it asks for, send the
/// results back, and repeat until the model gives a final text answer.
/// </summary>
public sealed class AssistantService(
    IChatModel model,
    OrderTools tools,
    TimeProvider clock,
    IOptions<ClaudeOptions> options,
    ILogger<AssistantService> log)
{
    public const int MaxToolRounds = 8;

    public const string GiveUpReply = "Sorry, I couldn't finish looking that up. Please try a more specific question.";
    public const string RefusalReply = "I can't help with that. I can answer questions about orders, payments, deliveries and reconciliation.";
    public const string TruncatedReply = "My answer was cut off. Please ask about fewer orders at a time.";

    public string SystemPrompt =>
        $"""
        You are the order operations assistant for a Dubai restaurant group (brands: Saffron Grill, Bao Street).
        Operations and finance staff ask you about orders, payments, deliveries and whether the money matches.

        Rules:
        - Always use the tools to look up facts. Never guess order details, amounts, times or statuses.
        - For any question about mismatches, missing refunds, short payments, commissions or "does it add up", call reconcile_orders. Quote its amounts; never do money arithmetic yourself.
        - If a tool returns an error or nothing is found, say so plainly.
        - Only answer questions about this restaurant group's orders. Politely decline anything else.
        - Amounts are in AED. Show times in Dubai time (UTC+4), like "7:30 pm".
        - Keep answers short: 1-3 sentences, or a short bullet list for several orders. Lead with the answer.
        - When something needs action (a refund to issue, money to claim back), say what and how much.
        - Today's date in Dubai is {clock.GetUtcNow().ToOffset(SampleData.DubaiOffset):dddd d MMMM yyyy}.
        """;

    public async Task<AssistantAnswer> AskAsync(IReadOnlyList<ChatMessage> history, CancellationToken cancellationToken = default)
    {
        await foreach (var e in RunAsync(history, cancellationToken))
            if (e is AnswerReady ready) return ready.Answer;
        throw new UnreachableException("The agent loop always ends with an answer.");
    }

    public async IAsyncEnumerable<AgentEvent> RunAsync(
        IReadOnlyList<ChatMessage> history,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        var messages = history.ToList();
        var trace = new List<ToolCallTrace>();
        var usage = TokenUsage.Zero;
        var system = SystemPrompt;

        AnswerReady Finish(string reply, int calls)
        {
            var cost = options.Value.EstimateCost(usage);
            var elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            log.LogInformation(
                "Answered in {ElapsedMs} ms: {ModelCalls} model calls, {ToolCalls} tool calls, {InputTokens} in / {OutputTokens} out tokens ({CacheRead} cached), ~${Cost:0.00000}",
                elapsed, calls, trace.Count, usage.InputTokens, usage.OutputTokens, usage.CacheReadTokens, cost);
            return new AnswerReady(new AssistantAnswer(reply, trace, usage, cost, calls, elapsed));
        }

        for (var round = 1; round <= MaxToolRounds + 1; round++)
        {
            var reply = await model.CompleteAsync(system, messages, OrderTools.Definitions, cancellationToken);
            usage += reply.Usage ?? TokenUsage.Zero;

            switch (reply.StopReason)
            {
                case StopReasons.Refusal:
                    yield return Finish(RefusalReply, round);
                    yield break;
                case StopReasons.MaxTokens:
                    // A cut-off reply may hold a half-written tool call, so it is never executed.
                    yield return Finish(reply.Text is { Length: > 0 } partial ? $"{partial}\n\n({TruncatedReply})" : TruncatedReply, round);
                    yield break;
            }

            if (!reply.WantsTools)
            {
                yield return Finish(reply.Text is { Length: > 0 } text ? text : GiveUpReply, round);
                yield break;
            }

            if (round > MaxToolRounds) break;

            // Keep the whole reply (thinking blocks included): the API needs them with the tool calls.
            messages.Add(new ChatMessage(Role.Assistant, reply.Content));

            // Every tool_use must get a tool_result, all in one user message.
            var results = new List<ContentBlock>();
            foreach (var call in reply.Content.OfType<ToolUseBlock>())
            {
                yield return new ToolStarted(call.Id, call.Name, OrderTools.Describe(call.Name, call.Input), call.Input);
                var result = tools.Execute(call.Name, call.Input);
                trace.Add(new ToolCallTrace(call.Id, call.Name, call.Input, result.Json, result.IsError));
                results.Add(new ToolResultBlock(call.Id, result.Json, result.IsError));
                yield return new ToolFinished(call.Id, call.Name, result.IsError);
            }
            messages.Add(new ChatMessage(Role.User, results));
        }

        log.LogWarning("Gave up after {Rounds} tool rounds", MaxToolRounds);
        yield return Finish(GiveUpReply, MaxToolRounds + 1);
    }
}
