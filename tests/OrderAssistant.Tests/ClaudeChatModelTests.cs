using System.Text.Json;
using System.Text.Json.Nodes;
using OrderAssistant.Api.Ai;
using OrderAssistant.Api.Tools;
using Sdk = Anthropic.Models.Messages;

namespace OrderAssistant.Tests;

/// <summary>The mapping between our provider-neutral types and the Anthropic SDK (no network).</summary>
public class ClaudeChatModelTests
{
    private static Sdk.Message Response(string content, string stopReason) =>
        JsonSerializer.Deserialize<Sdk.Message>($$"""
        {
          "id": "msg_01", "type": "message", "role": "assistant", "model": "claude-haiku-5-5",
          "content": {{content}},
          "stop_reason": "{{stopReason}}", "stop_sequence": null,
          "usage": { "input_tokens": 1200, "output_tokens": 80, "cache_read_input_tokens": 900, "cache_creation_input_tokens": 0 }
        }
        """)!;

    private static JsonNode RequestJson(IReadOnlyList<ChatMessage> messages) =>
        JsonNode.Parse(JsonSerializer.Serialize(
            ClaudeChatModel.BuildRequest(new ClaudeOptions(), "You are helpful.", messages, OrderTools.Definitions)))!["RawBodyData"]!;

    [Fact]
    public void FromSdk_ReadsThinkingToolUseStopReasonAndUsage()
    {
        var reply = ClaudeChatModel.FromSdk(Response("""
            [
              { "type": "thinking", "thinking": "", "signature": "sig-abc" },
              { "type": "text", "text": "Let me check that order." },
              { "type": "tool_use", "id": "toolu_01", "name": "get_order", "input": { "order_id": "1042" } }
            ]
            """, "tool_use"));

        Assert.Equal(StopReasons.ToolUse, reply.StopReason);
        Assert.True(reply.WantsTools);
        Assert.Equal("sig-abc", Assert.IsType<ThinkingBlock>(reply.Content[0]).Signature);
        var tool = Assert.IsType<ToolUseBlock>(reply.Content[2]);
        Assert.Equal("1042", tool.Input.GetProperty("order_id").GetString());
        Assert.Equal(new TokenUsage(1200, 80, 900, 0), reply.Usage);
    }

    [Fact]
    public void FromSdk_RefusalIsNotAToolCall()
    {
        var reply = ClaudeChatModel.FromSdk(Response("[]", "refusal"));

        Assert.Equal(StopReasons.Refusal, reply.StopReason);
        Assert.False(reply.WantsTools);
    }

    [Fact]
    public void BuildRequest_SendsThinkingBackWithSignature_AndToolResultsInAnthropicFormat()
    {
        var input = JsonSerializer.SerializeToElement(new { order_id = "7777" });
        var body = RequestJson(
        [
            ChatMessage.User("What about order 7777?"),
            new ChatMessage(Role.Assistant, [new ThinkingBlock("", "sig-abc"), new ToolUseBlock("toolu_01", "get_order", input)]),
            new ChatMessage(Role.User, [new ToolResultBlock("toolu_01", "{\"error\":\"not found\"}", IsError: true)]),
        ]);

        var assistant = body["messages"]![1]!["content"]!;
        Assert.Equal("thinking", (string)assistant[0]!["type"]!);
        Assert.Equal("sig-abc", (string)assistant[0]!["signature"]!);
        Assert.Equal("7777", (string)assistant[1]!["input"]!["order_id"]!);

        var result = body["messages"]![2]!["content"]![0]!;
        Assert.Equal("tool_result", (string)result["type"]!);
        Assert.Equal("toolu_01", (string)result["tool_use_id"]!);
        Assert.True((bool)result["is_error"]!);
    }

    [Fact]
    public void BuildRequest_CachesSystemPrompt_SetsEffort_AndSendsEveryToolSchema()
    {
        var body = RequestJson([ChatMessage.User("hi")]);

        Assert.Equal("ephemeral", (string)body["system"]![0]!["cache_control"]!["type"]!);
        Assert.Equal("low", (string)body["output_config"]!["effort"]!);
        var tools = body["tools"]!.AsArray();
        Assert.Equal(OrderTools.Definitions.Count, tools.Count);
        var reconcile = tools.Single(t => (string)t!["name"]! == "reconcile_orders")!;
        Assert.Equal("object", (string)reconcile["input_schema"]!["type"]!);
        Assert.NotNull(reconcile["input_schema"]!["properties"]!["date"]);
    }

    [Fact]
    public async Task WithoutApiKey_ThrowsNotConfigured()
    {
        var previous = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
        try
        {
            var model = new ClaudeChatModel(Microsoft.Extensions.Options.Options.Create(new ClaudeOptions()));
            await Assert.ThrowsAsync<ModelNotConfiguredException>(() =>
                model.CompleteAsync("s", [ChatMessage.User("hi")], OrderTools.Definitions));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", previous);
        }
    }
}
