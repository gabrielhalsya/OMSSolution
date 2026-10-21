using Microsoft.EntityFrameworkCore;
using Oms.Domain.Entities;

namespace Oms.Infrastructure.Persistence;

public class OmsDbContext : DbContext
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<User> Users => Set<User>();

    public OmsDbContext(DbContextOptions<OmsDbContext> options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Product configuration
        modelBuilder.Entity<Product>(b =>
        {
            b.ToTable("Products");
            b.HasKey(p => p.Id);
            b.Property(p => p.Name).IsRequired().HasMaxLength(200);
            b.Property(p => p.Description).HasMaxLength(1000);
            b.Property(p => p.Price).HasPrecision(18, 2);
            b.Property(p => p.StockQuantity).IsRequired();

            // Optimistic Concurrency Token:
            // Maps to PostgreSQL 'xmin' system column via IsRowVersion()
            b.Property(p => p.Version).IsRowVersion();
        });

        // Order configuration
        modelBuilder.Entity<Order>(b =>
        {
            b.ToTable("Orders");
            b.HasKey(o => o.Id);
            b.Property(o => o.CustomerId).IsRequired();
            b.Property(o => o.ShippingAddress).IsRequired().HasMaxLength(500);
            b.Property(o => o.Status).HasConversion<int>().IsRequired();
            b.Property(o => o.TotalAmount).HasPrecision(18, 2);
            b.Property(o => o.CreatedAtUtc).IsRequired();

            b.HasMany(o => o.Items)
                .WithOne(i => i.Order)
                .HasForeignKey(i => i.OrderId)
                .OnDelete(DeleteBehavior.Cascade);

            // Optimistic Concurrency Token:
            // Maps to PostgreSQL 'xmin' system column via IsRowVersion()
            b.Property(o => o.Version).IsRowVersion();
        });

        // OrderItem configuration
        modelBuilder.Entity<OrderItem>(b =>
        {
            b.ToTable("OrderItems");
            b.HasKey(i => i.Id);
            b.Property(i => i.ProductId).IsRequired();
            b.Property(i => i.ProductName).IsRequired().HasMaxLength(200);
            b.Property(i => i.UnitPrice).HasPrecision(18, 2);
            b.Property(i => i.Quantity).IsRequired();
        });

        // User configuration
        modelBuilder.Entity<User>(b =>
        {
            b.ToTable("Users");
            b.HasKey(u => u.Id);
            b.Property(u => u.Email).IsRequired().HasMaxLength(256);
            b.HasIndex(u => u.Email).IsUnique();
            b.Property(u => u.PasswordHash).IsRequired();
            b.Property(u => u.FullName).IsRequired().HasMaxLength(100);
            b.Property(u => u.Role).IsRequired().HasMaxLength(50);
            b.Property(u => u.CreatedAtUtc).IsRequired();
        });
    }
}
