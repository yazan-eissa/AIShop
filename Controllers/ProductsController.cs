// ======================================================================
// קובץ: Controllers/ProductsController.cs
// Controller של הקטלוג: רשימת מוצרים עם חיפוש, סינון ומיון, ודף מוצר בודד.
// ======================================================================

using AIShop.Data;
using AIShop.Models;
using AIShop.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIShop.Controllers;

public class ProductsController : Controller
{
    private readonly AppDbContext _db;
    /// <summary>מקבל את ה-DbContext דרך Dependency Injection.</summary>
    public ProductsController(AppDbContext db) => _db = db;

    // GET /Products?q=laptop&categoryId=1&minPrice=500&maxPrice=1000&inStock=true&onSale=true&sort=price_asc
    /// <summary>GET /Products — בונה שאילתת LINQ אחת לפי החיפוש, הסינונים והמיון ומציג את הקטלוג.</summary>
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] ProductListViewModel vm)
    {
        var now = DateTime.Now;
        IQueryable<Product> q = _db.Products.Visible().Include(p => p.Category);

        if (vm.MinPrice < 0m || vm.MaxPrice < 0m)
            vm.Errors.Add("Prices in the filter cannot be negative.");
        if (vm.MinPrice.HasValue && vm.MaxPrice.HasValue && vm.MinPrice > vm.MaxPrice)
            vm.Errors.Add("The minimum price cannot be greater than the maximum price.");

        if (!string.IsNullOrWhiteSpace(vm.Q))
        {
            // Oracle LIKE is case-sensitive, so compare upper-case values (full or partial match).
            var term = vm.Q.Trim().ToUpper();
            q = q.Where(p => p.Name.ToUpper().Contains(term)
                          || p.Category!.Name.ToUpper().Contains(term)
                          || p.Description.ToUpper().Contains(term)
                          || (p.Specifications != null && p.Specifications.ToUpper().Contains(term)));
        }
        if (vm.CategoryId.HasValue) q = q.Where(p => p.CategoryId == vm.CategoryId);
        if (vm.Errors.Count == 0)
        {
            if (vm.MinPrice.HasValue) q = q.CurrentPriceAtLeast(now, vm.MinPrice.Value);
            if (vm.MaxPrice.HasValue) q = q.CurrentPriceAtMost(now, vm.MaxPrice.Value);
        }
        if (vm.InStock) q = q.Where(p => p.Stock > 0);
        if (vm.OnSale) q = q.DiscountActiveAt(now);

        q = vm.Sort switch
        {
            "price_asc" => q.OrderByCurrentPrice(now, descending: false),
            "price_desc" => q.OrderByCurrentPrice(now, descending: true),
            "popular" => q.OrderByPopularity(),
            _ => q.OrderBy(p => p.Name),
        };

        vm.Products = await q.ToListAsync();
        vm.Categories = await _db.Categories.OrderBy(c => c.Name).ToListAsync();
        return View(vm);
    }

    /// <summary>GET /Products/Details/{id} — דף מוצר. מחזיר 404 אם המוצר לא קיים, נמחק או מוסתר (למי שאינו Admin).</summary>
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var product = await _db.Products.Include(p => p.Category).FirstOrDefaultAsync(p => p.Id == id);
        bool isAdmin = User.IsInRole(Roles.Admin);
        if (product == null || product.IsDeleted || (product.IsHidden && !isAdmin))
            return NotFound(); // 404 → friendly status page
        return View(product);
    }
}
