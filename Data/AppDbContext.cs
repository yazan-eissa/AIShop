// ======================================================================
// קובץ: Data/AppDbContext.cs
// ה-DbContext של EF Core: הטבלאות, הקשרים, האינדקסים הייחודיים ואילוצי ה-CHECK ב-Oracle.
// ======================================================================

using AIShop.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AIShop.Data;

public class AppDbContext : IdentityDbContext<ApplicationUser>
{
    /// <summary>מקבל את הגדרות החיבור ל-Oracle מ-Program.cs.</summary>
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<CartItem> CartItems => Set<CartItem>();
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();

    /// <summary>מגדיר את מבנה המסד: אורכי שדות ל-Identity, CHECK על מלאי/מחיר/כמות, CheckoutId ייחודי ו-Restrict על מחיקת מוצר שהוזמן.</summary>
    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b); // Identity tables

        // Oracle: give Identity's unbounded strings a max length so they become NVARCHAR2, not NCLOB
        // (NCLOB columns cannot be compared in WHERE clauses, which Identity does for ConcurrencyStamp).
        b.Entity<ApplicationUser>(e =>
        {
            e.Property(u => u.ConcurrencyStamp).HasMaxLength(256);
            e.Property(u => u.SecurityStamp).HasMaxLength(256);
            e.Property(u => u.PasswordHash).HasMaxLength(512);
            e.Property(u => u.PhoneNumber).HasMaxLength(50);
        });
        b.Entity<IdentityRole>(e => e.Property(r => r.ConcurrencyStamp).HasMaxLength(256));
        b.Entity<IdentityUserClaim<string>>(e =>
        {
            e.Property(c => c.ClaimType).HasMaxLength(256);
            e.Property(c => c.ClaimValue).HasMaxLength(1000);
        });
        b.Entity<IdentityRoleClaim<string>>(e =>
        {
            e.Property(c => c.ClaimType).HasMaxLength(256);
            e.Property(c => c.ClaimValue).HasMaxLength(1000);
        });
        b.Entity<IdentityUserLogin<string>>(e => e.Property(l => l.ProviderDisplayName).HasMaxLength(256));
        b.Entity<IdentityUserToken<string>>(e => e.Property(t => t.Value).HasMaxLength(1000));

        b.Entity<Category>(e =>
        {
            e.HasIndex(c => c.Name).IsUnique();
        });

        b.Entity<Product>(e =>
        {
            // Last line of defence: the database itself refuses negative stock / invalid prices.
            // Oracle EF Core quotes identifiers, so column names are case-sensitive here.
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Products_Stock_NonNegative", "\"Stock\" >= 0");
                t.HasCheckConstraint("CK_Products_Price_Positive", "\"Price\" > 0");
            });
            e.HasOne(p => p.Category).WithMany(c => c.Products)
             .HasForeignKey(p => p.CategoryId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(p => p.Name);
        });

        b.Entity<CartItem>(e =>
        {
            e.HasIndex(c => new { c.UserId, c.ProductId }).IsUnique();
            e.HasOne(c => c.User).WithMany().HasForeignKey(c => c.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(c => c.Product).WithMany().HasForeignKey(c => c.ProductId).OnDelete(DeleteBehavior.Cascade);
        });

        b.Entity<Order>(e =>
        {
            // Idempotency: the same checkout confirmation can never create two orders.
            e.HasIndex(o => o.CheckoutId).IsUnique();
            e.HasOne(o => o.User).WithMany(u => u.Orders).HasForeignKey(o => o.UserId).OnDelete(DeleteBehavior.Restrict);
            e.Property(o => o.Status).HasConversion<int>();
            e.Property(o => o.PaymentStatus).HasConversion<int>();
        });

        b.Entity<OrderItem>(e =>
        {
            e.ToTable(t => t.HasCheckConstraint("CK_OrderItems_Quantity_Positive", "\"Quantity\" > 0"));
            e.HasOne(i => i.Order).WithMany(o => o.Items).HasForeignKey(i => i.OrderId).OnDelete(DeleteBehavior.Cascade);
            // Restrict: a product that appears in orders can only be soft-deleted.
            e.HasOne(i => i.Product).WithMany(p => p.OrderItems).HasForeignKey(i => i.ProductId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
