using Microsoft.EntityFrameworkCore;

namespace OrderAssistant.Api.Data.Postgres;

/// <summary>What to do with the sample data when the app starts (Development only).</summary>
public enum SeedMode
{
    /// <summary>Never touch the data.</summary>
    Off,
    /// <summary>Load the sample data only if the orders table is empty (the default).</summary>
    IfEmpty,
    /// <summary>Delete all data and load fresh sample data, so "today" and "yesterday" are current again.</summary>
    Reset,
}

public sealed class DatabaseOptions
{
    public SeedMode Seed { get; set; } = SeedMode.Off;
}

public static class DatabaseSetup
{
    /// <summary>
    /// Uses PostgreSQL when <c>ConnectionStrings:Orders</c> is set, otherwise the in-memory sample store.
    /// That keeps the unit tests and evals runnable without a database.
    /// </summary>
    public static IServiceCollection AddOrderStore(this IServiceCollection services, IConfiguration config)
    {
        var connectionString = config.GetConnectionString("Orders");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddSingleton<IOrderStore, InMemoryOrderStore>();
            return services;
        }

        services.AddDbContextFactory<OrdersDbContext>(o => o.UseNpgsql(connectionString));
        services.AddSingleton<IOrderStore, PostgresOrderStore>();
        services.Configure<DatabaseOptions>(config.GetSection("Database"));
        return services;
    }

    /// <summary>Applies pending migrations, then seeds sample data if configured (Development only).</summary>
    public static async Task PrepareDatabaseAsync(this WebApplication app)
    {
        var factory = app.Services.GetService<IDbContextFactory<OrdersDbContext>>();
        if (factory is null) return; // in-memory store

        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Database");
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        log.LogInformation("Using PostgreSQL; schema is up to date");

        var mode = app.Configuration.GetSection("Database").Get<DatabaseOptions>()?.Seed ?? SeedMode.Off;
        if (!app.Environment.IsDevelopment() || mode == SeedMode.Off) return;

        var seeded = await SampleDataSeeder.SeedAsync(db, app.Services.GetRequiredService<TimeProvider>().GetUtcNow(), mode);
        log.LogInformation(seeded ? "Loaded sample data (seed mode {Mode})" : "Sample data already present, not seeding (seed mode {Mode})", mode);
    }
}

public static class SampleDataSeeder
{
    /// <summary>Loads <see cref="SampleData.Create"/> for <paramref name="now"/>. Returns false if nothing was done.</summary>
    public static async Task<bool> SeedAsync(OrdersDbContext db, DateTimeOffset now, SeedMode mode, CancellationToken ct = default)
    {
        if (mode == SeedMode.Off) return false;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (mode == SeedMode.Reset)
            await db.Database.ExecuteSqlRawAsync(
                "TRUNCATE orders, order_items, payments, refunds, deliveries, delivery_events, payouts RESTART IDENTITY CASCADE", ct);
        else if (await db.Orders.AnyAsync(ct))
            return false;

        var data = SampleData.Create(now);
        db.Orders.AddRange(data.Orders.Select(RowMapping.ToRow));
        db.Payments.AddRange(data.Payments.Select(RowMapping.ToRow));
        db.Deliveries.AddRange(data.Deliveries.Select(RowMapping.ToRow));
        db.Payouts.AddRange(data.Payouts.Select(RowMapping.ToRow));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return true;
    }
}
