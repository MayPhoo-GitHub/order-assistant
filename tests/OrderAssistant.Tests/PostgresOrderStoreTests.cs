using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OrderAssistant.Api.Data;
using OrderAssistant.Api.Data.Postgres;
using OrderAssistant.Api.Domain;
using OrderAssistant.Api.Reconciliation;
using Testcontainers.PostgreSql;

namespace OrderAssistant.Tests;

/// <summary>
/// A real PostgreSQL for the integration tests. Uses the database in the ORDERS_TEST_CONNECTION environment
/// variable if set (CI uses a postgres service), otherwise starts a throwaway container with Testcontainers
/// (needs Docker). Run only the fast tests with: dotnet test --filter "Category!=Integration"
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    public IDbContextFactory<OrdersDbContext> DbFactory { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable("ORDERS_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            _container = new PostgreSqlBuilder("postgres:18.7-alpine").Build();
            await _container.StartAsync();
            connectionString = _container.GetConnectionString();
        }

        DbFactory = new Factory(new DbContextOptionsBuilder<OrdersDbContext>().UseNpgsql(connectionString).Options);
        await using var db = DbFactory.CreateDbContext();
        await db.Database.MigrateAsync();
        await SampleDataSeeder.SeedAsync(db, FixedClock.Evening, SeedMode.Reset);
    }

    public async Task DisposeAsync()
    {
        if (_container is not null) await _container.DisposeAsync();
    }

    private sealed class Factory(DbContextOptions<OrdersDbContext> options) : IDbContextFactory<OrdersDbContext>
    {
        public OrdersDbContext CreateDbContext() => new(options);
    }
}

[Trait("Category", "Integration")]
public class PostgresOrderStoreTests(PostgresFixture db) : IClassFixture<PostgresFixture>
{
    private readonly IOrderStore _postgres = new PostgresOrderStore(db.DbFactory);
    private readonly IOrderStore _memory = Build.Store;

    // Records holding lists compare by reference, so compare their JSON instead.
    private static string Json(object? o) => JsonSerializer.Serialize(o);

    public static TheoryData<string> OrderIds()
    {
        var data = new TheoryData<string>("#1042", "order 1035", "9999", "", "abc");
        foreach (var o in SampleData.Create(FixedClock.Evening).Orders) data.Add(o.OrderId);
        return data;
    }

    [Theory]
    [MemberData(nameof(OrderIds))]
    public void Lookups_MatchInMemoryStore(string id)
    {
        Assert.Equal(Json(_memory.GetOrder(id)), Json(_postgres.GetOrder(id)));
        Assert.Equal(Json(_memory.GetPayment(id)), Json(_postgres.GetPayment(id)));
        Assert.Equal(Json(_memory.GetDelivery(id)), Json(_postgres.GetDelivery(id)));
        Assert.Equal(Json(_memory.GetPayout(id)), Json(_postgres.GetPayout(id)));
    }

    public static TheoryData<string, OrderSearch> Searches() => new()
    {
        { "everything", new OrderSearch() },
        { "yesterday", new OrderSearch(Date: Build.Yesterday) },
        { "today", new OrderSearch(Date: Build.Today) },
        { "two days ago", new OrderSearch(Date: Build.Yesterday.AddDays(-1)) },
        { "cancelled", new OrderSearch(Status: OrderStatus.Cancelled) },
        { "talabat", new OrderSearch(Channel: OrderChannel.Talabat) },
        { "restaurant, any case", new OrderSearch(Restaurant: "bao street") },
        { "branch", new OrderSearch(Restaurant: "JLT") },
        { "like wildcard is literal", new OrderSearch(Restaurant: "%") },
        { "combined", new OrderSearch(OrderStatus.Delivered, OrderChannel.App, "Saffron", Build.Today) },
    };

    [Theory]
    [MemberData(nameof(Searches))]
    public void Search_MatchesInMemoryStore(string name, OrderSearch search)
    {
        _ = name;
        var expected = _memory.SearchOrders(search);
        var actual = _postgres.SearchOrders(search);
        Assert.Equal(expected.Select(o => o.OrderId), actual.Select(o => o.OrderId));
        Assert.Equal(Json(expected), Json(actual));
    }

    [Fact]
    public void Money_RoundTripsExactly()
    {
        var payout = _postgres.GetPayout("1041")!;
        Assert.Equal(16.52m, payout.Commission);
        Assert.Equal(42.48m, payout.NetPaid);
    }

    [Fact]
    public void Reconcile_Yesterday_FindsSameIssuesAsInMemory()
    {
        var report = new Reconciler(_postgres).ForDate(Build.Yesterday);

        Assert.Equal(["1034", "1035", "1036"], report.Issues.Select(i => i.OrderId).Distinct().Order());
        Assert.Equal(23.20m, report.OwedToRestaurant);
        Assert.Equal(113m, report.OwedToCustomers);
        Assert.Equal(Json(new Reconciler(_memory).ForDate(Build.Yesterday)), Json(report));
    }

    [Fact]
    public async Task Seed_Daily_ReloadsOnlyOnANewDay()
    {
        await using var ctx = db.DbFactory.CreateDbContext();
        try
        {
            Assert.False(await SampleDataSeeder.SeedAsync(ctx, FixedClock.Evening.AddHours(3), SeedMode.Daily)); // 11 pm, same day

            Assert.True(await SampleDataSeeder.SeedAsync(ctx, FixedClock.Evening.AddDays(1), SeedMode.Daily));
            var yesterday = new PostgresOrderStore(db.DbFactory).SearchOrders(new OrderSearch(Date: Build.Today));
            Assert.Equal(["1034", "1035", "1036", "1037"], yesterday.Select(o => o.OrderId));
        }
        finally
        {
            // Put the shared data back for the other tests.
            await SampleDataSeeder.SeedAsync(ctx, FixedClock.Evening, SeedMode.Reset);
        }
    }

    [Fact]
    public async Task Seed_IfEmpty_DoesNotDuplicate()
    {
        await using var ctx = db.DbFactory.CreateDbContext();
        Assert.False(await SampleDataSeeder.SeedAsync(ctx, FixedClock.Evening, SeedMode.IfEmpty));
        Assert.Equal(13, await ctx.Orders.CountAsync());
    }
}
