using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace OrderAssistant.Api.Data.Postgres;

public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
{
    public DbSet<OrderRow> Orders => Set<OrderRow>();
    public DbSet<OrderItemRow> OrderItems => Set<OrderItemRow>();
    public DbSet<PaymentRow> Payments => Set<PaymentRow>();
    public DbSet<RefundRow> Refunds => Set<RefundRow>();
    public DbSet<DeliveryRow> Deliveries => Set<DeliveryRow>();
    public DbSet<DeliveryEventRow> DeliveryEvents => Set<DeliveryEventRow>();
    public DbSet<PayoutRow> Payouts => Set<PayoutRow>();

    // Money is numeric: exact, never float. Plain numeric (not numeric(12,2)) keeps each value as written,
    // so 46 stays 46 and 23.20 stays 23.20, exactly like the in-memory store. A check constraint still
    // rejects more than 2 decimal places (see AddMoneyChecks).
    private const string Money = "numeric";

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<OrderRow>(e =>
        {
            e.ToTable("orders");
            e.HasKey(o => o.OrderId);
            e.Property(o => o.OrderId).HasMaxLength(20);
            e.Property(o => o.Channel).HasConversion<string>().HasMaxLength(30);
            e.Property(o => o.Status).HasConversion<string>().HasMaxLength(30);
            e.Property(o => o.DeliveryFee).HasColumnType(Money);
            e.HasIndex(o => o.PlacedAt);
            e.HasMany(o => o.Items).WithOne().HasForeignKey(i => i.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<OrderItemRow>(e =>
        {
            e.ToTable("order_items");
            e.Property(i => i.UnitPrice).HasColumnType(Money);
            e.HasIndex(i => new { i.OrderId, i.Position }).IsUnique();
        });

        b.Entity<PaymentRow>(e =>
        {
            e.ToTable("payments");
            e.HasKey(p => p.PaymentId);
            e.Property(p => p.PaymentId).HasMaxLength(30);
            e.Property(p => p.Method).HasConversion<string>().HasMaxLength(30);
            e.Property(p => p.Status).HasConversion<string>().HasMaxLength(30);
            e.Property(p => p.Amount).HasColumnType(Money);
            e.Property(p => p.Currency).HasColumnType("char(3)");
            e.HasIndex(p => p.OrderId).IsUnique();
            e.HasOne<OrderRow>().WithOne().HasForeignKey<PaymentRow>(p => p.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(p => p.Refunds).WithOne().HasForeignKey(f => f.PaymentId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<RefundRow>(e =>
        {
            e.ToTable("refunds");
            e.Property(f => f.Amount).HasColumnType(Money);
            e.HasIndex(f => new { f.PaymentId, f.Position }).IsUnique();
        });

        b.Entity<DeliveryRow>(e =>
        {
            e.ToTable("deliveries");
            e.HasKey(d => d.OrderId);
            e.HasOne<OrderRow>().WithOne().HasForeignKey<DeliveryRow>(d => d.OrderId).OnDelete(DeleteBehavior.Cascade);
            e.HasMany(d => d.Events).WithOne().HasForeignKey(ev => ev.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<DeliveryEventRow>(e =>
        {
            e.ToTable("delivery_events");
            e.HasIndex(ev => new { ev.OrderId, ev.Position }).IsUnique();
        });

        b.Entity<PayoutRow>(e =>
        {
            e.ToTable("payouts");
            e.HasKey(p => p.OrderId);
            e.Property(p => p.GrossAmount).HasColumnType(Money);
            e.Property(p => p.Commission).HasColumnType(Money);
            e.Property(p => p.NetPaid).HasColumnType(Money);
            e.HasOne<OrderRow>().WithOne().HasForeignKey<PayoutRow>(p => p.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        UseSnakeCaseNames(b);
        AddMoneyChecks(b);
    }

    private static void AddMoneyChecks(ModelBuilder b)
    {
        foreach (var entity in b.Model.GetEntityTypes())
        foreach (var p in entity.GetProperties().Where(p => p.GetColumnType() == Money))
        {
            var column = p.GetColumnName();
            entity.AddCheckConstraint($"ck_{entity.GetTableName()}_{column}_cents", $"scale({column}) <= 2");
        }
    }

    /// <summary>PlacedAt → placed_at, PK_orders → pk_orders, so the tables are pleasant to query by hand.</summary>
    private static void UseSnakeCaseNames(ModelBuilder b)
    {
        foreach (var entity in b.Model.GetEntityTypes())
        {
            foreach (var p in entity.GetProperties()) p.SetColumnName(Snake(p.Name));
            foreach (var k in entity.GetKeys()) k.SetName(Snake(k.GetName()!));
            foreach (var fk in entity.GetForeignKeys()) fk.SetConstraintName(Snake(fk.GetConstraintName()!));
            foreach (var ix in entity.GetIndexes()) ix.SetDatabaseName(Snake(ix.GetDatabaseName()!));
        }
    }

    private static string Snake(string name)
    {
        var sb = new StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c) && i > 0 && name[i - 1] != '_' && !char.IsUpper(name[i - 1])) sb.Append('_');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}

/// <summary>Lets `dotnet ef migrations add` build the model without a running database or app config.</summary>
public sealed class OrdersDbContextDesignFactory : IDesignTimeDbContextFactory<OrdersDbContext>
{
    public OrdersDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<OrdersDbContext>()
            .UseNpgsql("Host=localhost;Database=orders_design_time")
            .Options);
}
