using OrderAssistant.Api.Domain;

namespace OrderAssistant.Api.Data.Postgres;

// Database rows. The domain records (Order, Payment, ...) stay plain and database-free;
// these classes are what EF Core maps to tables, and RowMapping converts between the two.

public sealed class OrderRow
{
    public required string OrderId { get; set; }
    public required string Restaurant { get; set; }
    public required string Branch { get; set; }
    public required string CustomerName { get; set; }
    public OrderChannel Channel { get; set; }
    public OrderStatus Status { get; set; }
    public DateTimeOffset PlacedAt { get; set; }
    public decimal DeliveryFee { get; set; }
    public string? CancellationReason { get; set; }
    public List<OrderItemRow> Items { get; set; } = [];
}

public sealed class OrderItemRow
{
    public long Id { get; set; }
    public required string OrderId { get; set; }
    /// <summary>Keeps the items in the order they were added.</summary>
    public int Position { get; set; }
    public required string Item { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
}

public sealed class PaymentRow
{
    public required string PaymentId { get; set; }
    public required string OrderId { get; set; }
    public PaymentMethod Method { get; set; }
    public PaymentStatus Status { get; set; }
    public decimal Amount { get; set; }
    public required string Currency { get; set; }
    public required string Gateway { get; set; }
    public DateTimeOffset? CapturedAt { get; set; }
    public string? FailureReason { get; set; }
    public List<RefundRow> Refunds { get; set; } = [];
}

public sealed class RefundRow
{
    public long Id { get; set; }
    public required string PaymentId { get; set; }
    public int Position { get; set; }
    public decimal Amount { get; set; }
    public DateTimeOffset RefundedAt { get; set; }
    public required string Reason { get; set; }
}

public sealed class DeliveryRow
{
    public required string OrderId { get; set; }
    public required string Provider { get; set; }
    public string? RiderName { get; set; }
    public DateTimeOffset? EstimatedArrival { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }
    public List<DeliveryEventRow> Events { get; set; } = [];
}

public sealed class DeliveryEventRow
{
    public long Id { get; set; }
    public required string OrderId { get; set; }
    public int Position { get; set; }
    public DateTimeOffset At { get; set; }
    public required string Description { get; set; }
}

public sealed class PayoutRow
{
    public required string OrderId { get; set; }
    public required string Aggregator { get; set; }
    public decimal GrossAmount { get; set; }
    public decimal Commission { get; set; }
    public decimal NetPaid { get; set; }
    public DateTimeOffset? PaidOutAt { get; set; }
}

/// <summary>Converts between domain records and database rows.</summary>
public static class RowMapping
{
    // Postgres stores timestamptz in UTC. The rest of the app (and the in-memory store) uses Dubai time,
    // so convert back on the way out. It is the same instant either way.
    private static DateTimeOffset Utc(DateTimeOffset t) => t.ToUniversalTime();
    private static DateTimeOffset? Utc(DateTimeOffset? t) => t?.ToUniversalTime();
    private static DateTimeOffset Dubai(DateTimeOffset t) => t.ToOffset(SampleData.DubaiOffset);
    private static DateTimeOffset? Dubai(DateTimeOffset? t) => t?.ToOffset(SampleData.DubaiOffset);

    public static OrderRow ToRow(Order o) => new()
    {
        OrderId = o.OrderId, Restaurant = o.Restaurant, Branch = o.Branch, CustomerName = o.CustomerName,
        Channel = o.Channel, Status = o.Status, PlacedAt = Utc(o.PlacedAt), DeliveryFee = o.DeliveryFee,
        CancellationReason = o.CancellationReason,
        Items = o.Lines.Select((l, i) => new OrderItemRow
            { OrderId = o.OrderId, Position = i, Item = l.Item, Quantity = l.Quantity, UnitPrice = l.UnitPrice }).ToList(),
    };

    public static Order ToDomain(OrderRow r) => new(
        r.OrderId, r.Restaurant, r.Branch, r.CustomerName, r.Channel, r.Status, Dubai(r.PlacedAt),
        r.Items.OrderBy(i => i.Position).Select(i => new OrderLine(i.Item, i.Quantity, i.UnitPrice)).ToList(),
        r.DeliveryFee, r.CancellationReason);

    public static PaymentRow ToRow(Payment p) => new()
    {
        PaymentId = p.PaymentId, OrderId = p.OrderId, Method = p.Method, Status = p.Status, Amount = p.Amount,
        Currency = p.Currency, Gateway = p.Gateway, CapturedAt = Utc(p.CapturedAt), FailureReason = p.FailureReason,
        Refunds = p.Refunds.Select((f, i) => new RefundRow
            { PaymentId = p.PaymentId, Position = i, Amount = f.Amount, RefundedAt = Utc(f.RefundedAt), Reason = f.Reason }).ToList(),
    };

    public static Payment ToDomain(PaymentRow r) => new(
        r.PaymentId, r.OrderId, r.Method, r.Status, r.Amount, r.Currency, r.Gateway, Dubai(r.CapturedAt),
        r.Refunds.OrderBy(f => f.Position).Select(f => new Refund(f.Amount, Dubai(f.RefundedAt), f.Reason)).ToList(),
        r.FailureReason);

    public static DeliveryRow ToRow(Delivery d) => new()
    {
        OrderId = d.OrderId, Provider = d.Provider, RiderName = d.RiderName,
        EstimatedArrival = Utc(d.EstimatedArrival), DeliveredAt = Utc(d.DeliveredAt),
        Events = d.Timeline.Select((e, i) => new DeliveryEventRow
            { OrderId = d.OrderId, Position = i, At = Utc(e.At), Description = e.Description }).ToList(),
    };

    public static Delivery ToDomain(DeliveryRow r) => new(
        r.OrderId, r.Provider, r.RiderName, Dubai(r.EstimatedArrival), Dubai(r.DeliveredAt),
        r.Events.OrderBy(e => e.Position).Select(e => new DeliveryEvent(Dubai(e.At), e.Description)).ToList());

    public static PayoutRow ToRow(AggregatorPayout p) => new()
    {
        OrderId = p.OrderId, Aggregator = p.Aggregator, GrossAmount = p.GrossAmount,
        Commission = p.Commission, NetPaid = p.NetPaid, PaidOutAt = Utc(p.PaidOutAt),
    };

    public static AggregatorPayout ToDomain(PayoutRow r) =>
        new(r.OrderId, r.Aggregator, r.GrossAmount, r.Commission, r.NetPaid, Dubai(r.PaidOutAt));
}
