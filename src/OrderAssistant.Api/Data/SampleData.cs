using OrderAssistant.Api.Domain;

namespace OrderAssistant.Api.Data;

/// <summary>
/// Made-up orders for two invented restaurant brands. Times are relative to "today" in Dubai
/// so the demo always looks current. No real customer or company data.
/// </summary>
public static class SampleData
{
    public static readonly TimeSpan DubaiOffset = TimeSpan.FromHours(4);

    public static SampleDataSet Create(DateTimeOffset now)
    {
        var local = now.ToOffset(DubaiOffset);
        var today = new DateTimeOffset(local.Date, DubaiOffset);
        var yesterday = today.AddDays(-1);
        DateTimeOffset T(DateTimeOffset day, int h, int m) => day.AddHours(h).AddMinutes(m);

        // Today's orders are written as if it's 7:30 pm, then shifted so they always sit just
        // before "now" (whatever time the demo is opened), within today as far as possible.
        var shift = local - T(today, 19, 30);
        if (shift < TimeSpan.FromHours(-12)) shift = TimeSpan.FromHours(-12);
        if (shift > TimeSpan.FromHours(4)) shift = TimeSpan.FromHours(4);
        DateTimeOffset Td(int h, int m) => T(today, h, m) + shift;

        var orders = new List<Order>
        {
            new("1034", "Bao Street", "Dubai Marina", "Noura", OrderChannel.Website, OrderStatus.Cancelled, T(yesterday, 18, 20),
                [new("Mushroom Bao", 2, 31m), new("Iced Matcha", 2, 21m)], 9m,
                CancellationReason: "Customer cancelled 10 minutes after ordering (changed plans)"),
            new("1035", "Saffron Grill", "JLT", "Omar", OrderChannel.Talabat, OrderStatus.Delivered, T(yesterday, 19, 10),
                [new("Chicken Biryani", 2, 38m), new("Mango Lassi", 2, 14m)], 0m),
            new("1036", "Bao Street", "Dubai Marina", "Priya", OrderChannel.App, OrderStatus.Delivered, T(yesterday, 20, 5),
                [new("Crispy Chicken Bao", 3, 29m), new("Truffle Fries", 1, 27m)], 9m),
            new("1037", "Saffron Grill", "Business Bay", "Daniel", OrderChannel.Website, OrderStatus.Delivered, T(yesterday, 21, 40),
                [new("Paneer Tikka", 1, 42m), new("Garlic Naan", 2, 9m)], 9m),
            new("1038", "Bao Street", "Dubai Marina", "Aisha", OrderChannel.App, OrderStatus.RejectedByRestaurant, Td(12, 15),
                [new("Beef Bulgogi Bao", 2, 32m), new("Iced Matcha", 1, 21m)], 0m,
                CancellationReason: "Restaurant rejected the order: kitchen closed early for maintenance"),
            new("1039", "Saffron Grill", "JLT", "Hamid", OrderChannel.App, OrderStatus.Delivered, Td(12, 50),
                [new("Mutton Biryani", 1, 46m), new("Gulab Jamun", 2, 12m), new("Raita", 1, 8m)], 9m),
            new("1040", "Bao Street", "Dubai Marina", "Sara", OrderChannel.Website, OrderStatus.Delivered, Td(13, 20),
                [new("Crispy Chicken Bao", 2, 29m), new("Kimchi Slaw", 1, 16m)], 9m),
            new("1041", "Saffron Grill", "Business Bay", "Leo", OrderChannel.Deliveroo, OrderStatus.Delivered, Td(13, 45),
                [new("Butter Chicken", 1, 44m), new("Jeera Rice", 1, 15m)], 0m),
            new("1042", "Saffron Grill", "JLT", "Fatima", OrderChannel.Talabat, OrderStatus.OutForDelivery, Td(18, 40),
                [new("Chicken Biryani", 2, 38m), new("Garlic Naan", 2, 9m), new("Mango Lassi", 1, 14m)], 0m),
            new("1043", "Bao Street", "Dubai Marina", "Ken", OrderChannel.App, OrderStatus.Placed, Td(18, 55),
                [new("Mushroom Bao", 2, 31m)], 9m),
            new("1044", "Saffron Grill", "Business Bay", "Mariam", OrderChannel.App, OrderStatus.Preparing, Td(19, 5),
                [new("Paneer Tikka", 1, 42m), new("Dal Makhani", 1, 34m), new("Garlic Naan", 3, 9m)], 9m),
            new("1045", "Bao Street", "Dubai Marina", "Yusuf", OrderChannel.Website, OrderStatus.OutForDelivery, Td(19, 12),
                [new("Beef Bulgogi Bao", 1, 32m), new("Truffle Fries", 1, 27m)], 9m),
            new("1046", "Saffron Grill", "JLT", "Elena", OrderChannel.App, OrderStatus.Cancelled, Td(19, 20),
                [new("Butter Chicken", 2, 44m)], 9m,
                CancellationReason: "Customer cancelled 3 minutes after ordering (wrong address)"),
        };

        var payments = new List<Payment>
        {
            // Cancelled order whose card payment was captured but never refunded (reconciliation issue).
            new("PAY-9034", "1034", PaymentMethod.Card, PaymentStatus.Captured, 113m, "AED", "Checkout.com (test)", T(yesterday, 18, 21), []),
            new("PAY-9035", "1035", PaymentMethod.PaidToAggregator, PaymentStatus.Captured, 104m, "AED", "Talabat (collected by aggregator)", T(yesterday, 19, 10), []),
            // Captured amount is lower than the order total: a reconciliation mismatch on purpose (for version 2).
            new("PAY-9036", "1036", PaymentMethod.Card, PaymentStatus.Captured, 105m, "AED", "Checkout.com (test)", T(yesterday, 20, 6), []),
            new("PAY-9037", "1037", PaymentMethod.CashOnDelivery, PaymentStatus.Captured, 69m, "AED", "Cash (rider)", T(yesterday, 22, 25), []),
            new("PAY-9038", "1038", PaymentMethod.Card, PaymentStatus.Refunded, 85m, "AED", "Checkout.com (test)", Td(12, 16),
                [new(85m, Td(12, 31), "Full refund: restaurant rejected the order")]),
            new("PAY-9039", "1039", PaymentMethod.ApplePay, PaymentStatus.PartiallyRefunded, 87m, "AED", "Network International (test)", Td(12, 51),
                [new(12m, Td(14, 2), "Partial refund: 1 Gulab Jamun missing from the bag")]),
            new("PAY-9040", "1040", PaymentMethod.Card, PaymentStatus.Captured, 83m, "AED", "Checkout.com (test)", Td(13, 21), []),
            new("PAY-9041", "1041", PaymentMethod.PaidToAggregator, PaymentStatus.Captured, 59m, "AED", "Deliveroo (collected by aggregator)", Td(13, 45), []),
            new("PAY-9042", "1042", PaymentMethod.PaidToAggregator, PaymentStatus.Captured, 108m, "AED", "Talabat (collected by aggregator)", Td(18, 40), []),
            new("PAY-9043", "1043", PaymentMethod.Card, PaymentStatus.Failed, 71m, "AED", "Checkout.com (test)", null, [],
                FailureReason: "Card declined by issuer: insufficient funds"),
            new("PAY-9044", "1044", PaymentMethod.ApplePay, PaymentStatus.Authorized, 112m, "AED", "Network International (test)", null, []),
            new("PAY-9045", "1045", PaymentMethod.CashOnDelivery, PaymentStatus.Pending, 68m, "AED", "Cash (rider)", null, []),
            new("PAY-9046", "1046", PaymentMethod.Card, PaymentStatus.Refunded, 97m, "AED", "Checkout.com (test)", Td(19, 20),
                [new(97m, Td(19, 24), "Full refund: customer cancelled before preparation")]),
        };

        var deliveries = new List<Delivery>
        {
            Delivered("1035", "Talabat rider", "Imran", T(yesterday, 19, 10), 42),
            Delivered("1036", "Own fleet", "Sunil", T(yesterday, 20, 5), 35),
            Delivered("1037", "Own fleet", "Rafael", T(yesterday, 21, 40), 45),
            Delivered("1039", "Own fleet", "Sunil", Td(12, 50), 38),
            Delivered("1040", "Own fleet", "Ahmed", Td(13, 20), 31),
            Delivered("1041", "Deliveroo rider", "Kofi", Td(13, 45), 29),
            new("1042", "Talabat rider", "Bilal", Td(19, 30), null,
            [
                new(Td(18, 40), "Order received from Talabat"),
                new(Td(18, 43), "Accepted by Saffron Grill JLT"),
                new(Td(19, 2), "Food ready, rider assigned (Bilal)"),
                new(Td(19, 9), "Picked up, out for delivery"),
            ]),
            new("1044", "Own fleet", null, Td(19, 50), null,
            [
                new(Td(19, 5), "Order received from app"),
                new(Td(19, 7), "Accepted, kitchen preparing"),
            ]),
            new("1045", "Own fleet", "Ahmed", Td(19, 45), null,
            [
                new(Td(19, 12), "Order received from website"),
                new(Td(19, 14), "Accepted by Bao Street Dubai Marina"),
                new(Td(19, 28), "Picked up, out for delivery (cash to collect: AED 68)"),
            ]),
        };

        // Contract commission: Talabat 25%, Deliveroo 28% (see SampleData.CommissionRates).
        var payouts = new List<AggregatorPayout>
        {
            // Talabat charged 30% instead of the contracted 25% (reconciliation issue).
            new("1035", "Talabat", 104m, 31.20m, 72.80m, T(today, 6, 0)),
            new("1041", "Deliveroo", 59m, 16.52m, 42.48m, null),
            // 1042 is still out for delivery, so no payout yet.
        };

        return new SampleDataSet(orders, payments, deliveries, payouts);
    }

    /// <summary>Contracted aggregator commission rates.</summary>
    public static readonly IReadOnlyDictionary<string, decimal> CommissionRates = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
    {
        ["Talabat"] = 0.25m,
        ["Deliveroo"] = 0.28m,
        ["Careem"] = 0.22m,
    };

    private static Delivery Delivered(string orderId, string provider, string rider, DateTimeOffset placed, int minutes) =>
        new(orderId, provider, rider, placed.AddMinutes(minutes), placed.AddMinutes(minutes),
        [
            new(placed, "Order received"),
            new(placed.AddMinutes(3), "Accepted by restaurant"),
            new(placed.AddMinutes(minutes - 15), $"Picked up by {rider}"),
            new(placed.AddMinutes(minutes), "Delivered"),
        ]);
}

public sealed record SampleDataSet(
    List<Order> Orders,
    List<Payment> Payments,
    List<Delivery> Deliveries,
    List<AggregatorPayout> Payouts);
