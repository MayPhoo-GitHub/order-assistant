namespace OrderAssistant.Api.Domain;

public enum OrderChannel { Website, App, Talabat, Deliveroo, Careem }

public enum OrderStatus { Placed, Accepted, Preparing, OutForDelivery, Delivered, Cancelled, RejectedByRestaurant }

public enum PaymentMethod { Card, ApplePay, CashOnDelivery, PaidToAggregator }

public enum PaymentStatus { Pending, Authorized, Captured, Failed, Refunded, PartiallyRefunded }

public record OrderLine(string Item, int Quantity, decimal UnitPrice)
{
    public decimal Total => Quantity * UnitPrice;
}

public record Order(
    string OrderId,
    string Restaurant,
    string Branch,
    string CustomerName,
    OrderChannel Channel,
    OrderStatus Status,
    DateTimeOffset PlacedAt,
    IReadOnlyList<OrderLine> Lines,
    decimal DeliveryFee,
    string? CancellationReason = null)
{
    public decimal Subtotal => Lines.Sum(l => l.Total);
    public decimal Total => Subtotal + DeliveryFee;
}

public record Refund(decimal Amount, DateTimeOffset RefundedAt, string Reason);

public record Payment(
    string PaymentId,
    string OrderId,
    PaymentMethod Method,
    PaymentStatus Status,
    decimal Amount,
    string Currency,
    string Gateway,
    DateTimeOffset? CapturedAt,
    IReadOnlyList<Refund> Refunds,
    string? FailureReason = null)
{
    public decimal RefundedTotal => Refunds.Sum(r => r.Amount);
}

public record DeliveryEvent(DateTimeOffset At, string Description);

public record Delivery(
    string OrderId,
    string Provider,
    string? RiderName,
    DateTimeOffset? EstimatedArrival,
    DateTimeOffset? DeliveredAt,
    IReadOnlyList<DeliveryEvent> Timeline);

/// <summary>What an aggregator (Talabat, Deliveroo) pays the restaurant for one order, after commission.</summary>
public record AggregatorPayout(
    string OrderId,
    string Aggregator,
    decimal GrossAmount,
    decimal Commission,
    decimal NetPaid,
    DateTimeOffset? PaidOutAt);

public enum IssueKind
{
    /// <summary>The gateway captured less (or more) than the order total.</summary>
    CaptureMismatch,
    /// <summary>The order was cancelled or rejected but the customer was not (fully) refunded.</summary>
    MissingRefund,
    /// <summary>The order was delivered but its payment never completed.</summary>
    UnpaidDelivery,
    /// <summary>The order has no payment record at all.</summary>
    MissingPayment,
    /// <summary>The aggregator's gross amount differs from the order total.</summary>
    PayoutGrossMismatch,
    /// <summary>The aggregator deducted a different commission than the contract rate.</summary>
    CommissionMismatch,
}

/// <summary>Who is short of money because of the issue.</summary>
public enum OwedTo { Restaurant, Customer }

public record ReconciliationIssue(
    string OrderId,
    IssueKind Kind,
    OwedTo OwedTo,
    decimal Expected,
    decimal Actual,
    string Detail)
{
    /// <summary>How much is owed to <see cref="OwedTo"/> (always zero or more).</summary>
    public decimal Amount => Math.Abs(Expected - Actual);
}

public record ReconciliationReport(
    string Scope,
    int OrdersChecked,
    int OrdersWithIssues,
    decimal OwedToRestaurant,
    decimal OwedToCustomers,
    IReadOnlyList<ReconciliationIssue> Issues);
