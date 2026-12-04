using System.Text.Json;
using OrderAssistant.Api.Ai;

namespace OrderAssistant.Tests;

public class AssistantServiceTests
{
    [Fact]
    public async Task RunsRequestedTool_ThenReturnsFinalAnswer()
    {
        var model = new FakeChatModel(
            FakeChatModel.Tool("call_1", "get_delivery_status", new { order_id = "1042" }),
            FakeChatModel.Text("Order 1042 is out for delivery with Bilal, expected by 7:30 pm."));

        var answer = await Build.Assistant(model).AskAsync([ChatMessage.User("Where is order 1042?")]);

        Assert.Equal("Order 1042 is out for delivery with Bilal, expected by 7:30 pm.", answer.Reply);
        var call = Assert.Single(answer.ToolCalls);
        Assert.Equal("get_delivery_status", call.Name);
        Assert.Contains("Bilal", call.Result);
        Assert.Equal(2, answer.ModelCalls);
    }

    [Fact]
    public async Task SendsToolResultBackToTheModel()
    {
        var model = new FakeChatModel(
            FakeChatModel.Tool("call_1", "get_payment", new { order_id = "1043" }),
            FakeChatModel.Text("The card payment failed: insufficient funds."));

        await Build.Assistant(model).AskAsync([ChatMessage.User("Did order 1043 get paid?")]);

        var toolResult = Assert.IsType<ToolResultBlock>(Assert.Single(model.Calls[1][^1].Content));
        Assert.Equal("call_1", toolResult.ToolUseId);
        Assert.Contains("insufficient funds", toolResult.Content);
        Assert.False(toolResult.IsError);
    }

    [Fact]
    public async Task KeepsThinkingBlocksWithTheToolCall()
    {
        // The API rejects a tool loop whose thinking blocks were dropped, so they must go back unchanged.
        var thinking = new ThinkingBlock("", "sig-abc");
        var toolUse = new ToolUseBlock("call_1", "get_order", JsonSerializer.SerializeToElement(new { order_id = "1042" }));
        var model = new FakeChatModel(
            new ModelReply([thinking, toolUse], StopReasons.ToolUse),
            FakeChatModel.Text("Done."));

        await Build.Assistant(model).AskAsync([ChatMessage.User("Order 1042?")]);

        var echoed = model.Calls[1][^2];
        Assert.Equal(Role.Assistant, echoed.Role);
        Assert.Equal([thinking, toolUse], echoed.Content);
    }

    [Fact]
    public async Task ParallelToolCalls_AllResultsGoBackInOneMessage()
    {
        var model = new FakeChatModel(
            FakeChatModel.Tools(
                ("call_1", "get_payment", new { order_id = "1038" }),
                ("call_2", "get_order", new { order_id = "1038" })),
            FakeChatModel.Text("Rejected and refunded."));

        var answer = await Build.Assistant(model).AskAsync([ChatMessage.User("Why was 1038 cancelled?")]);

        var results = model.Calls[1][^1].Content.Cast<ToolResultBlock>().Select(r => r.ToolUseId);
        Assert.Equal(["call_1", "call_2"], results);
        Assert.Equal(2, answer.ToolCalls.Count);
    }

    [Fact]
    public async Task MarksToolErrors()
    {
        var model = new FakeChatModel(
            FakeChatModel.Tool("call_1", "get_order", new { order_id = "7777" }),
            FakeChatModel.Text("I couldn't find order 7777."));

        var answer = await Build.Assistant(model).AskAsync([ChatMessage.User("What about order 7777?")]);

        Assert.True(Assert.IsType<ToolResultBlock>(Assert.Single(model.Calls[1][^1].Content)).IsError);
        Assert.True(Assert.Single(answer.ToolCalls).IsError);
    }

    [Fact]
    public async Task StopsAfterTooManyToolRounds()
    {
        var replies = Enumerable.Range(0, AssistantService.MaxToolRounds + 1)
            .Select(i => FakeChatModel.Tool($"call_{i}", "get_order", new { order_id = "1042" }))
            .ToArray();
        var model = new FakeChatModel(replies);

        var answer = await Build.Assistant(model).AskAsync([ChatMessage.User("Loop forever")]);

        Assert.Equal(AssistantService.GiveUpReply, answer.Reply);
        Assert.Equal(AssistantService.MaxToolRounds + 1, model.Calls.Count);
        Assert.Equal(AssistantService.MaxToolRounds, answer.ToolCalls.Count);
    }

    [Fact]
    public async Task Refusal_ReturnsPoliteDecline()
    {
        var model = new FakeChatModel(new ModelReply([], StopReasons.Refusal));

        var answer = await Build.Assistant(model).AskAsync([ChatMessage.User("something off-topic")]);

        Assert.Equal(AssistantService.RefusalReply, answer.Reply);
    }

    [Fact]
    public async Task MaxTokens_NeverRunsAHalfWrittenToolCall()
    {
        var model = new FakeChatModel(new ModelReply(
            [new ToolUseBlock("call_1", "get_order", JsonSerializer.SerializeToElement(new { }))], StopReasons.MaxTokens));

        var answer = await Build.Assistant(model).AskAsync([ChatMessage.User("All orders ever, in detail")]);

        Assert.Empty(answer.ToolCalls);
        Assert.Equal(AssistantService.TruncatedReply, answer.Reply);
    }

    [Fact]
    public async Task AddsUpTokenUsageAcrossRounds()
    {
        var model = new FakeChatModel(
            FakeChatModel.Tool("call_1", "get_order", new { order_id = "1042" }),
            FakeChatModel.Text("Out for delivery."));

        var answer = await Build.Assistant(model).AskAsync([ChatMessage.User("1042?")]);

        Assert.Equal(FakeChatModel.SomeUsage + FakeChatModel.SomeUsage, answer.Usage);
        Assert.True(answer.EstimatedCostUsd > 0);
    }

    [Fact]
    public async Task StreamsStepEventsBeforeTheAnswer()
    {
        var model = new FakeChatModel(
            FakeChatModel.Tool("call_1", "reconcile_orders", new { date = "yesterday" }),
            FakeChatModel.Text("Three orders don't match."));

        var events = new List<AgentEvent>();
        await foreach (var e in Build.Assistant(model).RunAsync([ChatMessage.User("What didn't match yesterday?")]))
            events.Add(e);

        Assert.Collection(events,
            e => Assert.Equal("Reconciling yesterday's orders", Assert.IsType<ToolStarted>(e).Label),
            e => Assert.False(Assert.IsType<ToolFinished>(e).IsError),
            e => Assert.Equal("Three orders don't match.", Assert.IsType<AnswerReady>(e).Answer.Reply));
    }

    [Fact]
    public void SystemPrompt_IncludesTodaysDubaiDate()
    {
        Assert.Contains("Saturday 5 December 2026", Build.Assistant(new FakeChatModel()).SystemPrompt);
    }
}
