using System.Text.Json;
using OrderAssistant.Api.Tools;

namespace OrderAssistant.Tests;

public class OrderToolsTests
{
    private readonly OrderTools _tools = Build.Tools;

    private JsonElement Run(string tool, object input) =>
        JsonDocument.Parse(_tools.Execute(tool, Build.Input(input)).Json).RootElement;

    [Fact]
    public void GetOrder_ReturnsTalabatOrderOutForDelivery()
    {
        var order = Run("get_order", new { order_id = "1042" });

        Assert.Equal("Talabat", order.GetProperty("channel").GetString());
        Assert.Equal("OutForDelivery", order.GetProperty("status").GetString());
        Assert.Equal(108m, order.GetProperty("total").GetDecimal());
    }

    [Fact]
    public void GetOrder_AcceptsHashPrefix()
    {
        var order = Run("get_order", new { order_id = "#1042" });

        Assert.Equal("1042", order.GetProperty("orderId").GetString());
    }

    [Fact]
    public void GetPayment_RejectedOrderWasFullyRefunded()
    {
        var payment = Run("get_payment", new { order_id = "1038" });

        Assert.Equal("Refunded", payment.GetProperty("status").GetString());
        Assert.Equal(85m, payment.GetProperty("refundedTotal").GetDecimal());
    }

    [Fact]
    public void SearchOrders_OutForDeliveryToday()
    {
        var result = Run("search_orders", new { status = "out_for_delivery", date = "today" });

        var ids = result.GetProperty("orders").EnumerateArray().Select(o => o.GetProperty("orderId").GetString());
        Assert.Equal(new[] { "1042", "1045" }, ids);
    }

    [Fact]
    public void SearchOrders_Yesterday()
    {
        var result = Run("search_orders", new { date = "yesterday" });

        Assert.Equal(4, result.GetProperty("count").GetInt32());
    }

    [Fact]
    public void UnknownOrder_ReturnsErrorInsteadOfThrowing()
    {
        var result = Run("get_delivery_status", new { order_id = "9999" });

        Assert.Contains("No delivery tracking found", result.GetProperty("error").GetString());
    }

    [Fact]
    public void InvalidStatus_ExplainsValidValues()
    {
        var result = Run("search_orders", new { status = "lost" });

        Assert.Contains("OutForDelivery", result.GetProperty("error").GetString());
    }

    [Fact]
    public void UnknownOrder_IsFlaggedAsError()
    {
        Assert.True(_tools.Execute("get_order", Build.Input(new { order_id = "9999" })).IsError);
        Assert.False(_tools.Execute("get_order", Build.Input(new { order_id = "1042" })).IsError);
    }

    [Fact]
    public void UnknownTool_ReturnsError()
    {
        var result = _tools.Execute("delete_everything", Build.Input(new { }));

        Assert.True(result.IsError);
        Assert.Contains("Unknown tool", result.Json);
    }

    [Fact]
    public void MissingRequiredField_ReturnsError()
    {
        var result = Run("get_payment", new { });

        Assert.Contains("order_id", result.GetProperty("error").GetString());
    }

    [Fact]
    public void BadDate_ExplainsTheFormat()
    {
        var result = Run("search_orders", new { date = "last tuesday" });

        Assert.Contains("YYYY-MM-DD", result.GetProperty("error").GetString());
    }

    [Fact]
    public void ReconcileOrders_Yesterday_FindsTheThreeMismatches()
    {
        var report = Run("reconcile_orders", new { date = "yesterday" });

        var issues = report.GetProperty("issues").EnumerateArray()
            .Select(i => (i.GetProperty("orderId").GetString(), i.GetProperty("kind").GetString()))
            .ToList();
        Assert.Equal(
            [("1034", "MissingRefund"), ("1035", "CommissionMismatch"), ("1036", "CaptureMismatch")],
            issues);
    }

    [Fact]
    public void ReconcileOrders_OneCleanOrder_HasNoIssues()
    {
        var report = Run("reconcile_orders", new { order_id = "1042" });

        Assert.Equal(0, report.GetProperty("issues").GetArrayLength());
        Assert.Equal(1, report.GetProperty("ordersChecked").GetInt32());
    }

    [Theory]
    [InlineData("get_delivery_status", "{\"order_id\":\"1042\"}", "Tracking delivery of #1042")]
    [InlineData("reconcile_orders", "{\"date\":\"yesterday\"}", "Reconciling yesterday's orders")]
    [InlineData("search_orders", "{\"status\":\"OutForDelivery\"}", "Searching orders (OutForDelivery)")]
    public void Describe_GivesAHumanLabel(string tool, string input, string expected)
    {
        Assert.Equal(expected, OrderTools.Describe(tool, JsonDocument.Parse(input).RootElement));
    }

    [Fact]
    public void EveryToolHasAnObjectSchema()
    {
        Assert.All(OrderTools.Definitions, t => Assert.Equal("object", t.InputSchema["type"]!.GetValue<string>()));
    }
}
