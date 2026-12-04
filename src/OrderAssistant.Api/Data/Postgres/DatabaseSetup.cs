using Microsoft.EntityFrameworkCore;
using Npgsql;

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
    /// <summary>
    /// For a hosted demo: load the sample data if the database is empty, and reload it once the newest order is
    /// from an earlier day (Dubai time), so "yesterday's orders" always means the planted mismatches.
    /// Checked on startup and every hour.
    /// </summary>
    Daily,
}

public sealed class DatabaseOptions
{
    public SeedMode Seed { get; set; } = SeedMode.Off;

    /// <summary>Seeding only runs in Development unless this is true (set it for a public demo only).</summary>
    public bool SeedOutsideDevelopment { get; set; }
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

        connectionString = FromUrl(connectionString);
        services.AddDbContextFactory<OrdersDbContext>(o => o.UseNpgsql(connectionString));
        services.AddSingleton<IOrderStore, PostgresOrderStore>();
        services.Configure<DatabaseOptions>(config.GetSection("Database"));
        if (config.GetSection("Database").Get<DatabaseOptions>()?.Seed == SeedMode.Daily)
            services.AddHostedService<DailySeedService>();
        return services;
    }

    /// <summary>
    /// Hosts such as Render give a URL (postgresql://user:password@host:port/database), but Npgsql wants
    /// key=value pairs. Converts the URL form; anything else is returned unchanged.
    /// </summary>
    public static string FromUrl(string connectionString)
    {
        if (!connectionString.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            && !connectionString.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
            return connectionString;

        var uri = new Uri(connectionString);
        var userInfo = uri.UserInfo.Split(':', 2);
        return new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
        }.ConnectionString;
    }

    internal static bool SeedingAllowed(IHostEnvironment env, DatabaseOptions options) =>
        options.Seed != SeedMode.Off && (env.IsDevelopment() || options.SeedOutsideDevelopment);

    /// <summary>Applies pending migrations, then seeds sample data if configured (Development only).</summary>
    public static async Task PrepareDatabaseAsync(this WebApplication app)
    {
        var factory = app.Services.GetService<IDbContextFactory<OrdersDbContext>>();
        if (factory is null) return; // in-memory store

        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Database");
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.MigrateAsync();
        log.LogInformation("Using PostgreSQL; schema is up to date");

        var options = app.Configuration.GetSection("Database").Get<DatabaseOptions>() ?? new DatabaseOptions();
        if (!SeedingAllowed(app.Environment, options)) return;

        var mode = options.Seed;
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

        if (mode == SeedMode.Daily)
        {
            // Only reload when the newest order is from an earlier Dubai day than now.
            var newest = await db.Orders.MaxAsync(o => (DateTimeOffset?)o.PlacedAt, ct);
            var today = DateOnly.FromDateTime(now.ToOffset(SampleData.DubaiOffset).DateTime);
            if (newest is { } n && DateOnly.FromDateTime(n.ToOffset(SampleData.DubaiOffset).DateTime) >= today) return false;
            mode = SeedMode.Reset;
        }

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

/// <summary>With <see cref="SeedMode.Daily"/>, checks every hour whether the demo data needs reloading for a new day.</summary>
public sealed class DailySeedService(
    IDbContextFactory<OrdersDbContext> dbFactory, TimeProvider clock, IHostEnvironment env,
    Microsoft.Extensions.Options.IOptions<DatabaseOptions> options, ILogger<DailySeedService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!DatabaseSetup.SeedingAllowed(env, options.Value)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(stoppingToken);
                if (await SampleDataSeeder.SeedAsync(db, clock.GetUtcNow(), SeedMode.Daily, stoppingToken))
                    log.LogInformation("Reloaded sample data for a new day");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Daily sample data check failed; will retry in an hour");
            }
        }
    }
}
