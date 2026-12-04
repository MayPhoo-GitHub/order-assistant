using OrderAssistant.Api.Data;
using OrderAssistant.Api.Domain;

namespace OrderAssistant.Api.Reconciliation;

/// <summary>
/// Compares each order with its payment and, for aggregator orders, the aggregator's payout.
/// All money arithmetic happens here, in code: the AI model only explains the result, it never
/// adds up amounts itself.
/// </summary>
public sealed class Reconciler(IOrderStore store)
{
    private static readonly OrderStatus[] Cancelled = [OrderStatus.Cancelled, OrderStatus.RejectedByRestaurant];
    private static readonly PaymentStatus[] MoneyTaken = [PaymentStatus.Captured, PaymentStatus.PartiallyRefunded, PaymentStatus.Refunded];
    private static readonly PaymentStatus[] NotCompleted = [PaymentStatus.Pending, PaymentStatus.Authorized, PaymentStatus.Failed];

    public ReconciliationReport ForDate(DateOnly date) =>
        Build($"orders placed on {date:yyyy-MM-dd}", store.SearchOrders(new OrderSearch(Date: date)));

    public ReconciliationReport ForOrder(string orderId) =>
        store.GetOrder(orderId) is { } order
            ? Build($"order {order.OrderId}", [order])
            : throw new ArgumentException($"No order found for '{orderId}'.");

    public ReconciliationReport ForAll() => Build("all orders", store.SearchOrders(new OrderSearch()));

    private ReconciliationReport Build(string scope, IReadOnlyList<Order> orders)
    {
        var issues = orders.SelectMany(Check).ToList();
        return new ReconciliationReport(
            scope,
            orders.Count,
            issues.Select(i => i.OrderId).Distinct().Count(),
            issues.Where(i => i.OwedTo == OwedTo.Restaurant).Sum(i => i.Amount),
            issues.Where(i => i.OwedTo == OwedTo.Customer).Sum(i => i.Amount),
            issues);
    }

    public IEnumerable<ReconciliationIssue> Check(Order order)
    {
        var payment = store.GetPayment(order.OrderId);
        if (payment is null)
        {
            if (!Cancelled.Contains(order.Status))
                yield return new(order.OrderId, IssueKind.MissingPayment, OwedTo.Restaurant, order.Total, 0m,
                    $"No payment record for a {order.Status} order of AED {order.Total}.");
        }
        else if (Cancelled.Contains(order.Status))
        {
            var taken = MoneyTaken.Contains(payment.Status) ? payment.Amount : 0m;
            if (payment.RefundedTotal < taken)
                yield return new(order.OrderId, IssueKind.MissingRefund, OwedTo.Customer, taken, payment.RefundedTotal,
                    $"Order was {order.Status} but AED {taken} was captured and only AED {payment.RefundedTotal} refunded.");
        }
        else if (order.Status == OrderStatus.Delivered && NotCompleted.Contains(payment.Status))
        {
            yield return new(order.OrderId, IssueKind.UnpaidDelivery, OwedTo.Restaurant, order.Total, 0m,
                $"Order was delivered but the {payment.Method} payment is {payment.Status}.");
        }
        else if (MoneyTaken.Contains(payment.Status) && payment.Amount != order.Total)
        {
            var owed = payment.Amount < order.Total ? OwedTo.Restaurant : OwedTo.Customer;
            yield return new(order.OrderId, IssueKind.CaptureMismatch, owed, order.Total, payment.Amount,
                $"{payment.Gateway} captured AED {payment.Amount} for an order total of AED {order.Total}.");
        }

        if (store.GetPayout(order.OrderId) is { } payout)
        {
            if (payout.GrossAmount != order.Total)
                yield return new(order.OrderId, IssueKind.PayoutGrossMismatch,
                    payout.GrossAmount < order.Total ? OwedTo.Restaurant : OwedTo.Customer,
                    order.Total, payout.GrossAmount,
                    $"{payout.Aggregator} reported a gross of AED {payout.GrossAmount} for an order total of AED {order.Total}.");

            if (SampleData.CommissionRates.TryGetValue(payout.Aggregator, out var rate))
            {
                var expectedCommission = Math.Round(payout.GrossAmount * rate, 2, MidpointRounding.AwayFromZero);
                if (payout.Commission != expectedCommission)
                {
                    var expectedNet = payout.GrossAmount - expectedCommission;
                    var charged = payout.GrossAmount == 0 ? 0 : payout.Commission / payout.GrossAmount;
                    yield return new(order.OrderId, IssueKind.CommissionMismatch,
                        payout.NetPaid < expectedNet ? OwedTo.Restaurant : OwedTo.Customer,
                        expectedNet, payout.NetPaid,
                        $"{payout.Aggregator} deducted AED {payout.Commission} commission ({charged * 100:0.#}%); the contract rate is {rate * 100:0.#}% (AED {expectedCommission}).");
                }
            }
        }
    }
}
