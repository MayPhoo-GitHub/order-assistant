using Microsoft.EntityFrameworkCore;

namespace OrderAssistant.Api.Data.Postgres;

/// <summary>
/// <see cref="IOrderStore"/> backed by PostgreSQL. Same behaviour as <see cref="InMemoryOrderStore"/>:
/// IDs like "#1042" are normalised, search filters match the same way, and results are ordered by time.
/// It is a singleton, so each call opens its own short-lived DbContext from the factory.
/// </summary>
public sealed class PostgresOrderStore(IDbContextFactory<OrdersDbContext> dbFactory) : IOrderStore
{
    public Domain.Order? GetOrder(string orderId)
    {
        var id = InMemoryOrderStore.Normalize(orderId);
        if (id.Length == 0) return null;
        using var db = dbFactory.CreateDbContext();
        var row = db.Orders.AsNoTracking().Include(o => o.Items).SingleOrDefault(o => o.OrderId == id);
        return row is null ? null : RowMapping.ToDomain(row);
    }

    public IReadOnlyList<Domain.Order> SearchOrders(OrderSearch search)
    {
        using var db = dbFactory.CreateDbContext();
        var query = db.Orders.AsNoTracking().Include(o => o.Items).AsQueryable();

        if (search.Status is { } status) query = query.Where(o => o.Status == status);
        if (search.Channel is { } channel) query = query.Where(o => o.Channel == channel);
        if (!string.IsNullOrWhiteSpace(search.Restaurant))
        {
            var pattern = $"%{EscapeLike(search.Restaurant)}%";
            query = query.Where(o => EF.Functions.ILike(o.Restaurant, pattern, "\\")
                                     || EF.Functions.ILike(o.Branch, pattern, "\\"));
        }
        if (search.Date is { } date)
        {
            // A day in Dubai time, as a UTC range, so the placed_at index can be used.
            var start = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), SampleData.DubaiOffset).ToUniversalTime();
            var end = start.AddDays(1);
            query = query.Where(o => o.PlacedAt >= start && o.PlacedAt < end);
        }

        return query.OrderBy(o => o.PlacedAt).ThenBy(o => o.OrderId)
            .AsEnumerable().Select(RowMapping.ToDomain).ToList();
    }

    public Domain.Payment? GetPayment(string orderId)
    {
        var id = InMemoryOrderStore.Normalize(orderId);
        if (id.Length == 0) return null;
        using var db = dbFactory.CreateDbContext();
        var row = db.Payments.AsNoTracking().Include(p => p.Refunds).SingleOrDefault(p => p.OrderId == id);
        return row is null ? null : RowMapping.ToDomain(row);
    }

    public Domain.Delivery? GetDelivery(string orderId)
    {
        var id = InMemoryOrderStore.Normalize(orderId);
        if (id.Length == 0) return null;
        using var db = dbFactory.CreateDbContext();
        var row = db.Deliveries.AsNoTracking().Include(d => d.Events).SingleOrDefault(d => d.OrderId == id);
        return row is null ? null : RowMapping.ToDomain(row);
    }

    public Domain.AggregatorPayout? GetPayout(string orderId)
    {
        var id = InMemoryOrderStore.Normalize(orderId);
        if (id.Length == 0) return null;
        using var db = dbFactory.CreateDbContext();
        var row = db.Payouts.AsNoTracking().SingleOrDefault(p => p.OrderId == id);
        return row is null ? null : RowMapping.ToDomain(row);
    }

    // "50%" should match the text "50%", not everything.
    private static string EscapeLike(string s) =>
        s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
