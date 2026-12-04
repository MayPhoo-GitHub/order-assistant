using OrderAssistant.Api.Domain;

namespace OrderAssistant.Tests;

public class ReconcilerTests
{
    private readonly OrderAssistant.Api.Reconciliation.Reconciler _reconciler = Build.Reconciler;

    private ReconciliationIssue IssueFor(string orderId) =>
        Assert.Single(_reconciler.ForOrder(orderId).Issues);

    [Fact]
    public void CancelledButNotRefunded_CustomerIsOwedTheFullAmount()
    {
        var issue = IssueFor("1034");

        Assert.Equal(IssueKind.MissingRefund, issue.Kind);
        Assert.Equal(OwedTo.Customer, issue.OwedTo);
        Assert.Equal(113m, issue.Amount);
    }

    [Fact]
    public void AggregatorOverchargedCommission_RestaurantIsOwedTheDifference()
    {
        var issue = IssueFor("1035");

        Assert.Equal(IssueKind.CommissionMismatch, issue.Kind);
        Assert.Equal(OwedTo.Restaurant, issue.OwedTo);
        Assert.Equal(78m, issue.Expected);   // 104 - 25% commission
        Assert.Equal(72.80m, issue.Actual);  // 104 - 30% commission
        Assert.Equal(5.20m, issue.Amount);
        Assert.Contains("30%", issue.Detail);
        Assert.Contains("25%", issue.Detail);
    }

    [Fact]
    public void UnderCapturedCard_RestaurantIsOwedTheShortfall()
    {
        var issue = IssueFor("1036");

        Assert.Equal(IssueKind.CaptureMismatch, issue.Kind);
        Assert.Equal(OwedTo.Restaurant, issue.OwedTo);
        Assert.Equal(123m, issue.Expected);
        Assert.Equal(105m, issue.Actual);
        Assert.Equal(18m, issue.Amount);
    }

    [Theory]
    [InlineData("1037")] // cash on delivery, collected in full
    [InlineData("1038")] // rejected, fully refunded
    [InlineData("1039")] // partial refund with a recorded reason is not a mismatch
    [InlineData("1041")] // Deliveroo payout at the contract rate
    [InlineData("1043")] // payment failed, but the order was never delivered
    [InlineData("1045")] // cash still to collect, order still out for delivery
    [InlineData("1046")] // cancelled, fully refunded
    public void LegitimateOrders_HaveNoIssues(string orderId)
    {
        Assert.Empty(_reconciler.ForOrder(orderId).Issues);
    }

    [Fact]
    public void Yesterday_TotalsWhoIsOwedWhat()
    {
        var report = _reconciler.ForDate(Build.Yesterday);

        Assert.Equal(4, report.OrdersChecked);
        Assert.Equal(3, report.OrdersWithIssues);
        Assert.Equal(23.20m, report.OwedToRestaurant);
        Assert.Equal(113m, report.OwedToCustomers);
    }

    [Fact]
    public void Today_IsClean()
    {
        Assert.Empty(_reconciler.ForDate(Build.Today).Issues);
    }

    [Fact]
    public void UnknownOrder_Throws()
    {
        Assert.Throws<ArgumentException>(() => _reconciler.ForOrder("9999"));
    }
}
