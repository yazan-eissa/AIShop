// ======================================================================
// קובץ: Data/SeedData.cs
// נתוני התחלה: תפקידים, משתמשי דמו, קטגוריות, 30 מוצרים (מ-seed-products.json) והזמנות היסטוריות.
// רץ בכל הפעלה, אבל מוסיף נתונים רק אם הטבלאות ריקות.
// ======================================================================

using System.Text.Json;
using AIShop.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace AIShop.Data;

/// <summary>
/// Creates roles, demo accounts, categories, products (from Data/seed-products.json) and a few historical orders.
/// Runs only when the tables are empty, so it is safe on every start-up.
/// </summary>
public static class SeedData
{
    public const string AdminEmail = "admin@aishop.local";
    public const string AdminPassword = "Admin#2027";
    public const string CustomerPassword = "Customer#2027";

    /// <summary>שורת קטגוריה כפי שהיא כתובה בקובץ ה-JSON.</summary>
    private record SeedCategory(string name, string? description);
    /// <summary>שורת מוצר כפי שהיא כתובה בקובץ ה-JSON.</summary>
    private record SeedProduct(string slug, string name, string category, decimal price, int stock,
                               string description, string? specs, decimal? discountPrice);
    /// <summary>מבנה קובץ seed-products.json כולו.</summary>
    private record SeedFile(List<SeedCategory> categories, List<SeedProduct> products);

    /// <summary>יוצר תפקידים, משתמשים, קטלוג והזמנות היסטוריות אם עדיין לא קיימים.</summary>
    public static async Task InitializeAsync(IServiceProvider services, string contentRoot)
    {
        var db = services.GetRequiredService<AppDbContext>();
        var userManager = services.GetRequiredService<UserManager<ApplicationUser>>();
        var roleManager = services.GetRequiredService<RoleManager<IdentityRole>>();

        // ---- Roles ----
        foreach (var role in new[] { Roles.Admin, Roles.Customer })
            if (!await roleManager.RoleExistsAsync(role))
                await roleManager.CreateAsync(new IdentityRole(role));

        // ---- Users ----
        await EnsureUserAsync(userManager, AdminEmail, "Shop Administrator", AdminPassword, Roles.Admin);
        var customers = new List<ApplicationUser>();
        foreach (var (email, name) in new[]
                 {
                     ("noa.levi@example.com", "Noa Levi"),
                     ("daniel.cohen@example.com", "Daniel Cohen"),
                     ("maya.friedman@example.com", "Maya Friedman"),
                     ("yosef.mizrahi@example.com", "Yosef Mizrahi"),
                 })
            customers.Add(await EnsureUserAsync(userManager, email, name, CustomerPassword, Roles.Customer));

        // ---- Catalog ----
        if (!await db.Categories.AnyAsync())
        {
            var json = await File.ReadAllTextAsync(Path.Combine(contentRoot, "Data", "seed-products.json"));
            var seed = JsonSerializer.Deserialize<SeedFile>(json)
                       ?? throw new InvalidOperationException("seed-products.json is empty.");

            var cats = seed.categories.ToDictionary(c => c.name, c => new Category { Name = c.name, Description = c.description });
            db.Categories.AddRange(cats.Values);

            var now = DateTime.Now;
            foreach (var p in seed.products)
            {
                db.Products.Add(new Product
                {
                    Name = p.name,
                    Description = p.description,
                    Specifications = p.specs,
                    Category = cats[p.category],
                    Price = p.price,
                    Stock = p.stock,
                    ImageUrl = $"/images/products/{p.slug}.svg",
                    // Demo discounts: started yesterday, end in 5 days (6 days total, within the 7-day limit)
                    DiscountPrice = p.discountPrice,
                    DiscountStart = p.discountPrice.HasValue ? now.Date.AddDays(-1) : null,
                    DiscountEnd = p.discountPrice.HasValue ? now.Date.AddDays(5).AddHours(23).AddMinutes(59) : null,
                });
            }
            await db.SaveChangesAsync();
        }

        // ---- Historical orders (give the "popularity" sort real data) ----
        if (!await db.Orders.AnyAsync())
        {
            var products = await db.Products.OrderBy(p => p.Id).ToListAsync();
            Product P(string namePart) => products.First(p => p.Name.Contains(namePart));

            var history = new (int customer, int daysAgo, OrderStatus status, (Product p, int qty)[] items)[]
            {
                (0, 40, OrderStatus.Delivered, new[] { (P("AirPods Pro"), 1), (P("iPhone 15 128"), 1) }),
                (1, 32, OrderStatus.Delivered, new[] { (P("Acer Aspire 5"), 1), (P("JBL Flip 6"), 2) }),
                (2, 21, OrderStatus.Delivered, new[] { (P("AirPods Pro"), 2) }),
                (3, 15, OrderStatus.Shipped,   new[] { (P("Galaxy S24"), 1), (P("Galaxy Buds2 Pro"), 1) }),
                (0, 9,  OrderStatus.Shipped,   new[] { (P("JBL Flip 6"), 1), (P("Fitbit Charge 6"), 1) }),
                (1, 4,  OrderStatus.Processing,new[] { (P("Sony WH-1000XM5"), 1) }),
                (2, 1,  OrderStatus.Pending,   new[] { (P("Acer Aspire 5"), 1), (P("AirPods Pro"), 1) }),
            };

            foreach (var (c, daysAgo, status, items) in history)
            {
                var order = new Order
                {
                    UserId = customers[c].Id,
                    CheckoutId = Guid.NewGuid().ToString(),
                    CreatedAt = DateTime.Now.AddDays(-daysAgo),
                    Status = status,
                    PaymentStatus = PaymentStatus.Paid,
                    ShippingAddress = c switch
                    {
                        0 => "12 Herzl St, Tel Aviv",
                        1 => "5 Jaffa Rd, Jerusalem",
                        2 => "33 HaNassi Blvd, Haifa",
                        _ => "8 Rager Blvd, Be'er Sheva",
                    },
                    CardLast4 = "4242",
                };
                foreach (var (p, qty) in items)
                    order.Items.Add(new OrderItem
                    {
                        ProductId = p.Id, ProductName = p.Name, Quantity = qty,
                        UnitPrice = p.Price, OriginalUnitPrice = p.Price,
                    });
                order.Total = order.Items.Sum(i => i.UnitPrice * i.Quantity);
                db.Orders.Add(order);
            }
            await db.SaveChangesAsync();
        }
    }

    /// <summary>יוצר משתמש (אם לא קיים) ומשייך אותו לתפקיד.</summary>
    private static async Task<ApplicationUser> EnsureUserAsync(UserManager<ApplicationUser> um,
        string email, string fullName, string password, string role)
    {
        var user = await um.FindByEmailAsync(email);
        if (user == null)
        {
            user = new ApplicationUser { UserName = email, Email = email, FullName = fullName, EmailConfirmed = true };
            var result = await um.CreateAsync(user, password);
            if (!result.Succeeded)
                throw new InvalidOperationException($"Could not create {email}: " +
                    string.Join("; ", result.Errors.Select(e => e.Description)));
        }
        if (!await um.IsInRoleAsync(user, role))
            await um.AddToRoleAsync(user, role);
        return user;
    }
}
