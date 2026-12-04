using OrderAssistant.Api.Domain;

namespace OrderAssistant.Api.Data;

public record OrderSearch(
    OrderStatus? Status = null,
    OrderChannel? Channel = null,
    string? Restaurant = null,
    DateOnly? Date = null);

public interface IOrderStore
{
    Order? GetOrder(string orderId);
    IReadOnlyList<Order> SearchOrders(OrderSearch search);
    Payment? GetPayment(string orderId);
    Delivery? GetDelivery(string orderId);
    AggregatorPayout? GetPayout(string orderId);
}

/// <summary>In-memory store seeded with <see cref="SampleData"/>. Used when no database is configured.</summary>
public sealed class InMemoryOrderStore : IOrderStore
{
    private readonly Dictionary<string, Order> _orders;
    private readonly Dictionary<string, Payment> _payments;
    private readonly Dictionary<string, Delivery> _deliveries;
    private readonly Dictionary<string, AggregatorPayout> _payouts;

    public InMemoryOrderStore(TimeProvider clock)
    {
        var data = SampleData.Create(clock.GetUtcNow());
        _orders = data.Orders.ToDictionary(o => o.OrderId);
        _payments = data.Payments.ToDictionary(p => p.OrderId);
        _deliveries = data.Deliveries.ToDictionary(d => d.OrderId);
        _payouts = data.Payouts.ToDictionary(p => p.OrderId);
    }

    public Order? GetOrder(string orderId) => _orders.GetValueOrDefault(Normalize(orderId));

    public IReadOnlyList<Order> SearchOrders(OrderSearch search) =>
        _orders.Values
            .Where(o => search.Status is null || o.Status == search.Status)
            .Where(o => search.Channel is null || o.Channel == search.Channel)
            .Where(o => string.IsNullOrWhiteSpace(search.Restaurant)
                        || o.Restaurant.Contains(search.Restaurant, StringComparison.OrdinalIgnoreCase)
                        || o.Branch.Contains(search.Restaurant, StringComparison.OrdinalIgnoreCase))
            .Where(o => search.Date is null
                        || DateOnly.FromDateTime(o.PlacedAt.ToOffset(SampleData.DubaiOffset).DateTime) == search.Date)
            .OrderBy(o => o.PlacedAt)
            .ToList();

    public Payment? GetPayment(string orderId) => _payments.GetValueOrDefault(Normalize(orderId));

    public Delivery? GetDelivery(string orderId) => _deliveries.GetValueOrDefault(Normalize(orderId));

    public AggregatorPayout? GetPayout(string orderId) => _payouts.GetValueOrDefault(Normalize(orderId));

    // Accepts "1042", "#1042" or "order 1042".
    internal static string Normalize(string orderId) =>
        new string(orderId.Where(char.IsDigit).ToArray());
}
