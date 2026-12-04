using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using OrderAssistant.Api.Ai;
using OrderAssistant.Api.Data;
using OrderAssistant.Api.Domain;
using OrderAssistant.Api.Reconciliation;
using OrderAssistant.Api.Tools;

namespace OrderAssistant.Api.Endpoints;

public record ChatTurn(string Role, string Text);

public record ChatRequest(IReadOnlyList<ChatTurn>? Messages);

public static class Endpoints
{
    public const string ChatRateLimit = "chat";
    public const int MaxTurns = 20;
    public const int MaxTurnLength = 2000;

    /// <summary>Plain REST endpoints: the same data the AI tools read.</summary>
    public static void MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/orders", (IOrderStore store, OrderStatus? status, OrderChannel? channel, string? restaurant, DateOnly? date) =>
            store.SearchOrders(new OrderSearch(status, channel, restaurant, date)));

        api.MapGet("/orders/{id}", (IOrderStore store, string id) =>
            store.GetOrder(id) is { } order ? Results.Ok(order) : Results.NotFound());

        api.MapGet("/orders/{id}/payment", (IOrderStore store, string id) =>
            store.GetPayment(id) is { } payment ? Results.Ok(payment) : Results.NotFound());

        api.MapGet("/orders/{id}/delivery", (IOrderStore store, string id) =>
            store.GetDelivery(id) is { } delivery ? Results.Ok(delivery) : Results.NotFound());

        api.MapGet("/orders/{id}/payout", (IOrderStore store, string id) =>
            store.GetPayout(id) is { } payout ? Results.Ok(payout) : Results.NotFound());

        // v2: reconciliation. GET /api/reconciliation?date=2026-12-02, or without a date for all orders.
        api.MapGet("/reconciliation", (Reconciler reconciler, DateOnly? date) =>
            date is { } d ? reconciler.ForDate(d) : reconciler.ForAll());
    }

    public static void MapChatEndpoints(this IEndpointRouteBuilder app)
    {
        // One JSON response when the answer is ready.
        app.MapPost("/api/chat", async (ChatRequest request, AssistantService assistant, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (Validate(request, out var history) is { } invalid) return invalid;
            try
            {
                return Results.Ok(ToDto(await assistant.AskAsync(history, ct)));
            }
            catch (Exception ex) when (ToProblem(ex, logs) is { } problem)
            {
                return Results.Problem(problem.Message, statusCode: problem.Status);
            }
        }).RequireRateLimiting(ChatRateLimit);

        // Server-sent events: a "step" event as each tool runs, then one "answer" (or "error") event.
        app.MapPost("/api/chat/stream", async (ChatRequest request, AssistantService assistant, HttpContext http, ILoggerFactory logs) =>
        {
            if (Validate(request, out var history) is { } invalid) return invalid;

            var ct = http.RequestAborted;
            http.Response.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            await using var events = assistant.RunAsync(history, ct).GetAsyncEnumerator(ct);
            while (true)
            {
                AgentEvent current;
                try
                {
                    if (!await events.MoveNextAsync()) break;
                    current = events.Current;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break; // The browser went away.
                }
                catch (Exception ex) when (ToProblem(ex, logs) is { } problem)
                {
                    await Send(http, "error", new { message = problem.Message, status = problem.Status });
                    break;
                }

                switch (current)
                {
                    case ToolStarted s:
                        await Send(http, "step", new { s.Id, s.Name, s.Label, s.Input, status = "running" });
                        break;
                    case ToolFinished f:
                        await Send(http, "step", new { f.Id, f.Name, status = f.IsError ? "error" : "done" });
                        break;
                    case AnswerReady a:
                        await Send(http, "answer", ToDto(a.Answer));
                        break;
                }
            }
            return Results.Empty;
        }).RequireRateLimiting(ChatRateLimit);
    }

    private static readonly JsonSerializerOptions Json = OrderTools.Json;

    private static async Task Send(HttpContext http, string name, object data)
    {
        await http.Response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(data, Json)}\n\n", http.RequestAborted);
        await http.Response.Body.FlushAsync(http.RequestAborted);
    }

    private static object ToDto(AssistantAnswer a) => new
    {
        reply = a.Reply,
        toolCalls = a.ToolCalls.Select(t => new { t.Name, t.Input, t.IsError, label = OrderTools.Describe(t.Name, t.Input) }),
        usage = new
        {
            a.Usage.InputTokens,
            a.Usage.OutputTokens,
            a.Usage.CacheReadTokens,
            a.Usage.CacheWriteTokens,
            costUsd = Math.Round(a.EstimatedCostUsd, 6),
            a.ModelCalls,
            a.ElapsedMs,
        },
    };

    internal static IResult? Validate(ChatRequest request, out List<ChatMessage> history)
    {
        history = [];
        var turns = request.Messages;
        if (turns is not { Count: > 0 } || turns[0].Role != "user" || turns[^1].Role != "user")
            return Results.BadRequest(new { error = "Send the conversation starting and ending with a user message." });

        if (turns.Any(t => t.Role is not ("user" or "assistant") || string.IsNullOrWhiteSpace(t.Text)))
            return Results.BadRequest(new { error = "Each message needs a role of user or assistant and some text." });

        if (turns.Count > MaxTurns || turns.Any(t => t.Text.Length > MaxTurnLength))
            return Results.BadRequest(new { error = "Conversation too long. Start a new chat." });

        history = turns.Select(t => t.Role == "user" ? ChatMessage.User(t.Text) : ChatMessage.Assistant(t.Text)).ToList();
        return null;
    }

    private sealed record Problem(string Message, int Status);

    private static Problem? ToProblem(Exception ex, ILoggerFactory logs)
    {
        switch (ex)
        {
            case ModelNotConfiguredException:
                return new Problem(ex.Message, StatusCodes.Status503ServiceUnavailable);
            case ModelUnavailableException:
                logs.CreateLogger("Chat").LogError(ex, "AI model call failed");
                return new Problem("The AI service is busy or unavailable right now. Please try again in a moment.", StatusCodes.Status502BadGateway);
            default:
                return null;
        }
    }
}
