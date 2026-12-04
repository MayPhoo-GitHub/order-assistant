using System.Text.Json;
using System.Text.Json.Nodes;
using OrderAssistant.Api.Ai;
using OrderAssistant.Api.Data;
using OrderAssistant.Api.Domain;
using OrderAssistant.Api.Reconciliation;

namespace OrderAssistant.Api.Tools;

/// <summary>What a tool returned: JSON for the model, and whether it is an error.</summary>
public sealed record ToolResult(string Json, bool IsError);

/// <summary>
/// The functions the AI model is allowed to call. Each one reads from <see cref="IOrderStore"/>,
/// so every answer the assistant gives is grounded in real (sample) data.
/// </summary>
public sealed class OrderTools(IOrderStore store, Reconciler reconciler, TimeProvider clock)
{
    public static readonly IReadOnlyList<ToolDefinition> Definitions =
    [
        new("get_order",
            "Get one order by its order number: restaurant, branch, channel (website/app/Talabat/Deliveroo/Careem), status, items, totals and any cancellation reason.",
            Schema(new() { ["order_id"] = Str("The order number, e.g. \"1042\".") }, "order_id")),

        new("search_orders",
            "Find orders by status, channel, restaurant/branch or date. Use it for questions about several orders, e.g. \"which orders are out for delivery?\" or \"Talabat orders yesterday\".",
            Schema(new()
            {
                ["status"] = Enum<OrderStatus>("Order status."),
                ["channel"] = Enum<OrderChannel>("Where the order came from."),
                ["restaurant"] = Str("Restaurant or branch name, e.g. \"Saffron Grill\" or \"JLT\"."),
                ["date"] = Str("\"today\", \"yesterday\" or a date as YYYY-MM-DD (Dubai time)."),
            })),

        new("get_payment",
            "Get the payment for an order: method, gateway, status (pending/authorized/captured/failed/refunded), amount captured, refunds and failure reason.",
            Schema(new() { ["order_id"] = Str("The order number.") }, "order_id")),

        new("get_delivery_status",
            "Get delivery tracking for an order: provider, rider, estimated arrival, delivered time and the timeline of events.",
            Schema(new() { ["order_id"] = Str("The order number.") }, "order_id")),

        new("reconcile_orders",
            "Check that orders, payments, refunds and aggregator payouts match, and list every mismatch with the amount and who is owed. " +
            "Use it for questions like \"which orders from yesterday don't match?\", \"did Talabat pay us correctly?\" or \"is anything wrong with order 1036?\". " +
            "Give either a date or an order_id; with neither, all orders are checked. The amounts are already calculated: quote them, don't recalculate.",
            Schema(new()
            {
                ["date"] = Str("\"today\", \"yesterday\" or a date as YYYY-MM-DD (Dubai time)."),
                ["order_id"] = Str("Check one order only."),
            })),
    ];

    /// <summary>Tool names mapped to a short label the UI shows while the tool runs.</summary>
    public static string Describe(string name, JsonElement input)
    {
        var id = Optional(input, "order_id");
        var date = Optional(input, "date");
        return name switch
        {
            "get_order" => $"Looking up order #{id}",
            "get_payment" => $"Checking payment for #{id}",
            "get_delivery_status" => $"Tracking delivery of #{id}",
            "search_orders" => "Searching orders" + Filters(input),
            "reconcile_orders" => id is not null ? $"Reconciling order #{id}"
                : date is not null ? $"Reconciling {date}'s orders" : "Reconciling all orders",
            _ => name,
        };
    }

    private static string Filters(JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object) return "";
        var parts = input.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).Select(p => p.Value.GetString()).ToList();
        return parts.Count > 0 ? $" ({string.Join(", ", parts)})" : "";
    }

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    public ToolResult Execute(string name, JsonElement input)
    {
        try
        {
            object? result = name switch
            {
                "get_order" => store.GetOrder(Required(input, "order_id")),
                "get_payment" => store.GetPayment(Required(input, "order_id")),
                "get_delivery_status" => store.GetDelivery(Required(input, "order_id")),
                "search_orders" => SearchOrders(input),
                "reconcile_orders" => Reconcile(input),
                _ => throw new ArgumentException($"Unknown tool '{name}'."),
            };
            return result is null
                ? Error($"No {What(name)} found for order '{Optional(input, "order_id")}'.")
                : new ToolResult(JsonSerializer.Serialize(result, Json), IsError: false);
        }
        catch (ArgumentException ex)
        {
            return Error(ex.Message);
        }
    }

    private static ToolResult Error(string message) =>
        new(JsonSerializer.Serialize(new { error = message }, Json), IsError: true);

    private static string What(string tool) => tool switch
    {
        "get_payment" => "payment",
        "get_delivery_status" => "delivery tracking",
        _ => "order",
    };

    private ReconciliationReport Reconcile(JsonElement input)
    {
        if (Optional(input, "order_id") is { } orderId) return reconciler.ForOrder(orderId);
        return ParseDate(Optional(input, "date")) is { } date ? reconciler.ForDate(date) : reconciler.ForAll();
    }

    private object SearchOrders(JsonElement input)
    {
        var search = new OrderSearch(
            Status: ParseEnum<OrderStatus>(Optional(input, "status")),
            Channel: ParseEnum<OrderChannel>(Optional(input, "channel")),
            Restaurant: Optional(input, "restaurant"),
            Date: ParseDate(Optional(input, "date")));

        var orders = store.SearchOrders(search);
        return new
        {
            count = orders.Count,
            orders = orders.Select(o => new { o.OrderId, o.Restaurant, o.Branch, o.Channel, o.Status, o.PlacedAt, o.Total }),
        };
    }

    private DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var today = DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(SampleData.DubaiOffset).DateTime);
        return value.Trim().ToLowerInvariant() switch
        {
            "today" => today,
            "yesterday" => today.AddDays(-1),
            var s when DateOnly.TryParseExact(s, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) => d,
            _ => throw new ArgumentException($"Could not read the date '{value}'. Use today, yesterday or YYYY-MM-DD."),
        };
    }

    private static string Required(JsonElement input, string key) =>
        Optional(input, key) ?? throw new ArgumentException($"Missing required field '{key}'.");

    private static string? Optional(JsonElement input, string key) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(key, out var v) && v.ValueKind != JsonValueKind.Null
            ? v.ToString()
            : null;

    private static T? ParseEnum<T>(string? value) where T : struct, System.Enum
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var cleaned = value.Replace("_", "").Replace(" ", "");
        return System.Enum.TryParse<T>(cleaned, ignoreCase: true, out var parsed)
            ? parsed
            : throw new ArgumentException($"'{value}' is not a valid {typeof(T).Name}. Use one of: {string.Join(", ", System.Enum.GetNames<T>())}.");
    }

    private static JsonObject Schema(Dictionary<string, JsonNode> properties, params string[] required)
    {
        var props = new JsonObject();
        foreach (var (k, v) in properties) props[k] = v;
        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
        };
    }

    private static JsonObject Str(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JsonObject Enum<T>(string description) where T : struct, System.Enum => new()
    {
        ["type"] = "string",
        ["description"] = description,
        ["enum"] = new JsonArray(System.Enum.GetNames<T>().Select(n => (JsonNode)n).ToArray()),
    };
}
