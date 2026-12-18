// ======================================================================
// קובץ: Controllers/AdminController.cs
// Controller של ממשק הניהול. כל הפעולות דורשות תפקיד Admin.
// ======================================================================

using AIShop.Data;
using AIShop.Models;
using AIShop.Services;
using AIShop.Services.Ai;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;

namespace AIShop.Controllers;

/// <summary>Every action requires the Admin role (checked on the server; customers get 403).</summary>
[Authorize(Roles = Roles.Admin)]
public class AdminController : Controller
{
    private static readonly string[] AllowedImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".gif" };
    private const long MaxImageBytes = 2 * 1024 * 1024;

    private readonly AppDbContext _db;
    private readonly UserManager<ApplicationUser> _users;
    private readonly AiDemoState _aiDemo;
    private readonly IWebHostEnvironment _env;
    private readonly IServiceScopeFactory _scopes;

    /// <summary>מקבל את המסד, Identity, מתג תקלת ה-AI ועוד שירותים דרך Dependency Injection.</summary>
    public AdminController(AppDbContext db, UserManager<ApplicationUser> users, AiDemoState aiDemo,
        IWebHostEnvironment env, IServiceScopeFactory scopes)
    {
        _db = db;
        _users = users;
        _aiDemo = aiDemo;
        _env = env;
        _scopes = scopes;
    }

    // ===================== Dashboard =====================
    /// <summary>דשבורד: מספרי מוצרים, הזמנות והכנסות, ומצב סימולציית תקלת ה-AI.</summary>
    public async Task<IActionResult> Index()
    {
        ViewBag.ProductCount = await _db.Products.Visible().CountAsync();
        ViewBag.HiddenCount = await _db.Products.CountAsync(p => p.IsHidden && !p.IsDeleted);
        ViewBag.OutOfStock = await _db.Products.Visible().CountAsync(p => p.Stock == 0);
        ViewBag.OrderCount = await _db.Orders.CountAsync();
        ViewBag.PendingCount = await _db.Orders.CountAsync(o => o.Status == OrderStatus.Pending);
        ViewBag.Revenue = await _db.Orders.Where(o => o.PaymentStatus == PaymentStatus.Paid).SumAsync(o => (decimal?)o.Total) ?? 0m;
        ViewBag.AiFailure = _aiDemo.SimulateFailure;
        return View();
    }

    /// <summary>POST — מדליק/מכבה סימולציה של תקלת AI (לצורך ההדגמה בהגנה).</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public IActionResult ToggleAiFailure()
    {
        _aiDemo.SimulateFailure = !_aiDemo.SimulateFailure;
        TempData["Info"] = _aiDemo.SimulateFailure
            ? "AI outage simulation is ON: the chat will return HTTP 503, the shop keeps working."
            : "AI outage simulation is OFF.";
        return RedirectToAction(nameof(Index));
    }

    // ===================== Products =====================
    /// <summary>רשימת כל המוצרים (כולל מוסתרים) לניהול.</summary>
    public async Task<IActionResult> Products()
    {
        var products = await _db.Products.Include(p => p.Category)
            .Where(p => !p.IsDeleted).OrderBy(p => p.Category!.Name).ThenBy(p => p.Name).ToListAsync();
        return View(products);
    }

    /// <summary>GET — טופס הוספת מוצר.</summary>
    [HttpGet]
    public async Task<IActionResult> CreateProduct()
    {
        await LoadCategoriesAsync();
        return View("ProductForm", new Product());
    }

    /// <summary>POST — מאמת ושומר מוצר חדש, כולל העלאת תמונה.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateProduct(
        [Bind("Name,Description,ImageUrl,CategoryId,Price,Stock,Specifications,DiscountPrice,DiscountStart,DiscountEnd,IsHidden")] Product product,
        IFormFile? imageFile)
    {
        await ValidateCategoryAsync(product.CategoryId);
        var uploaded = await SaveImageAsync(imageFile);
        if (uploaded != null) product.ImageUrl = uploaded;

        if (!ModelState.IsValid)
        {
            await LoadCategoriesAsync();
            return View("ProductForm", product);
        }
        product.CreatedAt = DateTime.Now;
        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        TempData["Success"] = $"\"{product.Name}\" was added.";
        return RedirectToAction(nameof(Products));
    }

    /// <summary>GET — טופס עריכת מוצר קיים.</summary>
    [HttpGet]
    public async Task<IActionResult> EditProduct(int id)
    {
        var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);
        if (product == null) return NotFound();
        await LoadCategoriesAsync();
        return View("ProductForm", product);
    }

    /// <summary>POST — שומר שינויים במוצר (מחיר, מפרט, הנחה). המלאי לא נערך כאן כדי לא לדרוס קניות.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> EditProduct(int id,
        [Bind("Id,Name,Description,ImageUrl,CategoryId,Price,Specifications,DiscountPrice,DiscountStart,DiscountEnd,IsHidden")] Product input,
        IFormFile? imageFile)
    {
        var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);
        if (product == null) return NotFound();

        ModelState.Remove(nameof(Product.Stock));
        await ValidateCategoryAsync(input.CategoryId);
        var uploaded = await SaveImageAsync(imageFile);

        if (!ModelState.IsValid)
        {
            input.Stock = product.Stock;
            await LoadCategoriesAsync();
            return View("ProductForm", input);
        }

        product.Name = input.Name;
        product.Description = input.Description;
        product.ImageUrl = uploaded ?? input.ImageUrl;
        product.CategoryId = input.CategoryId;
        product.Price = input.Price;
        product.Specifications = input.Specifications;
        product.DiscountPrice = input.DiscountPrice;
        product.DiscountStart = input.DiscountStart;
        product.DiscountEnd = input.DiscountEnd;
        product.IsHidden = input.IsHidden;
        await _db.SaveChangesAsync();

        TempData["Success"] = $"\"{product.Name}\" was updated.";
        return RedirectToAction(nameof(Products));
    }

    /// <summary>POST — מוסיף/מוריד מלאי בפקודת UPDATE אחת; נדחה אם המלאי היה יורד מתחת ל-0.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> AdjustStock(int id, int delta)
    {
        if (delta == 0 || Math.Abs(delta) > 100_000)
        {
            TempData["Error"] = "Enter a non-zero amount (up to 100,000).";
            return RedirectToAction(nameof(Products));
        }
        int updated = await _db.Products
            .Where(p => p.Id == id && !p.IsDeleted && p.Stock + delta >= 0)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock + delta));

        if (updated == 0)
            TempData["Error"] = "Stock was not changed: the quantity cannot become negative.";
        else
            TempData["Success"] = delta > 0 ? $"Added {delta} unit(s) to stock." : $"Removed {-delta} unit(s) from stock.";
        return RedirectToAction(nameof(Products));
    }

    /// <summary>POST — מסתיר/מחזיר מוצר מהקטלוג ומה-AI.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleHidden(int id)
    {
        var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);
        if (product == null) return NotFound();
        product.IsHidden = !product.IsHidden;
        await _db.SaveChangesAsync();
        TempData["Success"] = product.IsHidden
            ? $"\"{product.Name}\" is now hidden from the catalog and the AI assistant."
            : $"\"{product.Name}\" is visible again.";
        return RedirectToAction(nameof(Products));
    }

    /// <summary>POST — מוחק מוצר; אם הוא מופיע בהזמנות, מחיקה רכה (IsDeleted) כדי לשמור את ההיסטוריה.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteProduct(int id)
    {
        var product = await _db.Products.FirstOrDefaultAsync(p => p.Id == id && !p.IsDeleted);
        if (product == null) return NotFound();

        bool hasOrders = await _db.OrderItems.AnyAsync(i => i.ProductId == id);
        if (hasOrders)
        {
            product.IsDeleted = true;
            await _db.CartItems.Where(c => c.ProductId == id).ExecuteDeleteAsync();
        }
        else
        {
            _db.Products.Remove(product);
        }
        await _db.SaveChangesAsync();
        TempData["Success"] = $"\"{product.Name}\" was removed" + (hasOrders ? " (kept in previous orders)." : ".");
        return RedirectToAction(nameof(Products));
    }

    // ===================== Categories =====================
    /// <summary>רשימת הקטגוריות עם מספר המוצרים בכל אחת.</summary>
    public async Task<IActionResult> Categories()
    {
        var list = await _db.Categories.OrderBy(c => c.Name)
            .Select(c => new { c.Id, c.Name, c.Description, Count = c.Products.Count(p => !p.IsDeleted) })
            .ToListAsync();
        ViewBag.Counts = list.ToDictionary(x => x.Id, x => x.Count);
        return View(await _db.Categories.OrderBy(c => c.Name).ToListAsync());
    }

    /// <summary>POST — יוצר או מעדכן קטגוריה (שם ייחודי).</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveCategory([Bind("Id,Name,Description")] Category input)
    {
        if (!ModelState.IsValid)
        {
            TempData["Error"] = "Category name is required (max 60 characters).";
            return RedirectToAction(nameof(Categories));
        }
        var name = input.Name.Trim();
        if (await _db.Categories.AnyAsync(c => c.Name.ToUpper() == name.ToUpper() && c.Id != input.Id))
        {
            TempData["Error"] = $"A category named \"{name}\" already exists.";
            return RedirectToAction(nameof(Categories));
        }

        if (input.Id == 0)
            _db.Categories.Add(new Category { Name = name, Description = input.Description });
        else
        {
            var cat = await _db.Categories.FindAsync(input.Id);
            if (cat == null) return NotFound();
            cat.Name = name;
            cat.Description = input.Description;
        }
        await _db.SaveChangesAsync();
        TempData["Success"] = $"Category \"{name}\" saved.";
        return RedirectToAction(nameof(Categories));
    }

    /// <summary>POST — מוחק קטגוריה רק אם אין בה מוצרים ונשארות לפחות 4.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> DeleteCategory(int id)
    {
        var cat = await _db.Categories.FindAsync(id);
        if (cat == null) return NotFound();
        if (await _db.Products.AnyAsync(p => p.CategoryId == id))
            TempData["Error"] = $"\"{cat.Name}\" still has products. Move or remove them first.";
        else if (await _db.Categories.CountAsync() <= 4)
            TempData["Error"] = "The shop must keep at least four categories.";
        else
        {
            _db.Categories.Remove(cat);
            await _db.SaveChangesAsync();
            TempData["Success"] = $"Category \"{cat.Name}\" deleted.";
        }
        return RedirectToAction(nameof(Categories));
    }

    // ===================== Customers =====================
    /// <summary>רשימת הלקוחות עם מספר ההזמנות וסכום הקניות של כל אחד.</summary>
    public async Task<IActionResult> Customers()
    {
        var customers = await _users.GetUsersInRoleAsync(Roles.Customer);
        var ids = customers.Select(c => c.Id).ToList();
        var stats = await _db.Orders.Where(o => ids.Contains(o.UserId))
            .GroupBy(o => o.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count(), Total = g.Sum(o => o.Total) })
            .ToDictionaryAsync(x => x.UserId);

        var model = customers.Select(c => new CustomerSummary
        {
            Id = c.Id,
            FullName = c.FullName,
            Email = c.Email ?? "",
            RegisteredAt = c.RegisteredAt,
            OrderCount = stats.TryGetValue(c.Id, out var s) ? s.Count : 0,
            TotalSpent = stats.TryGetValue(c.Id, out var t) ? t.Total : 0,
        }).OrderBy(c => c.FullName).ToList();
        return View(model);
    }

    /// <summary>היסטוריית ההזמנות של לקוח מסוים.</summary>
    public async Task<IActionResult> CustomerOrders(string id)
    {
        var user = await _users.FindByIdAsync(id);
        if (user == null) return NotFound();
        ViewBag.Customer = user;
        var orders = await _db.Orders.Include(o => o.Items).Where(o => o.UserId == id)
            .OrderByDescending(o => o.CreatedAt).ToListAsync();
        return View(orders);
    }

    // ===================== Orders =====================
    /// <summary>כל ההזמנות, עם סינון לפי סטטוס.</summary>
    public async Task<IActionResult> Orders(OrderStatus? status)
    {
        var q = _db.Orders.Include(o => o.User).Include(o => o.Items).AsQueryable();
        if (status.HasValue) q = q.Where(o => o.Status == status);
        ViewBag.Status = status;
        return View(await q.OrderByDescending(o => o.CreatedAt).ToListAsync());
    }

    /// <summary>פרטי הזמנה לניהול.</summary>
    public async Task<IActionResult> OrderDetails(int id)
    {
        var order = await _db.Orders.Include(o => o.User).Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id);
        if (order == null) return NotFound();
        return View(order);
    }

    /// <summary>POST — משנה סטטוס הזמנה (Pending/Processing/Shipped/Delivered).</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> UpdateOrderStatus(int id, OrderStatus status)
    {
        if (!Enum.IsDefined(status))
        {
            TempData["Error"] = "Invalid order status.";
            return RedirectToAction(nameof(OrderDetails), new { id });
        }
        var order = await _db.Orders.FindAsync(id);
        if (order == null) return NotFound();
        order.Status = status;
        await _db.SaveChangesAsync();
        TempData["Success"] = $"Order #{id} is now {status}.";
        return RedirectToAction(nameof(OrderDetails), new { id });
    }

    // ===================== Concurrency demo (for the defense) =====================
    /// <summary>GET — דף הדגמת המקביליות: בחירת מוצר שיש לו מלאי.</summary>
    [HttpGet]
    public async Task<IActionResult> ConcurrencyDemo()
    {
        ViewBag.Products = new SelectList(
            await _db.Products.Visible().Where(p => p.Stock > 0).OrderBy(p => p.Stock).ThenBy(p => p.Name)
                .Select(p => new { p.Id, Label = p.Name + " (stock: " + p.Stock + ")" }).ToListAsync(),
            "Id", "Label");
        return View(model: null);
    }

    /// <summary>POST — שני לקוחות קונים בו-זמנית את כל היחידות שנותרו; מראה שרק אחד מצליח.</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> ConcurrencyDemo(int productId)
    {
        var product = await _db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId);
        if (product == null || !product.IsAvailable)
        {
            TempData["Error"] = "Choose a visible product that is in stock.";
            return RedirectToAction(nameof(ConcurrencyDemo));
        }
        var buyers = (await _users.GetUsersInRoleAsync(Roles.Customer)).OrderBy(u => u.Email).Take(2).ToList();
        if (buyers.Count < 2)
        {
            TempData["Error"] = "At least two customer accounts are needed for this demo.";
            return RedirectToAction(nameof(ConcurrencyDemo));
        }

        int qty = product.Stock;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = buyers.Select(async buyer =>
        {
            using var scope = _scopes.CreateScope();
            var orders = scope.ServiceProvider.GetRequiredService<OrderService>();
            await start.Task; // release both buyers at the same instant
            var r = await orders.PlaceOrderAsync(new PlaceOrderRequest(
                buyer.Id, Guid.NewGuid().ToString(),
                new() { new CheckoutItem(productId, qty) }, null, "Concurrency demo address, Tel Aviv",
                new PaymentInput { CardholderName = buyer.FullName, CardNumber = "4242424242424242", Expiry = "12/30", Cvv = "123" },
                ClearCartOnSuccess: false));
            return r.Success
                ? $"{buyer.FullName}: SUCCESS — order #{r.OrderId} for {qty} unit(s)."
                : $"{buyer.FullName}: REJECTED — {string.Join(" ", r.Errors)}";
        }).ToList();

        start.SetResult();
        var attempts = await Task.WhenAll(tasks);

        var after = await _db.Products.AsNoTracking().Where(p => p.Id == productId).Select(p => p.Stock).FirstAsync();
        await ConcurrencyDemo(); // reload dropdown
        return View(new ConcurrencyDemoResult
        {
            ProductName = product.Name, StockBefore = qty, StockAfter = after, Attempts = attempts.ToList(),
        });
    }

    // ===================== helpers =====================
    /// <summary>טוען את רשימת הקטגוריות לתיבת הבחירה בטופס המוצר.</summary>
    private async Task LoadCategoriesAsync() =>
        ViewBag.Categories = new SelectList(await _db.Categories.OrderBy(c => c.Name).ToListAsync(), "Id", "Name");

    /// <summary>מוודא שהקטגוריה שנבחרה קיימת במסד.</summary>
    private async Task ValidateCategoryAsync(int categoryId)
    {
        if (!await _db.Categories.AnyAsync(c => c.Id == categoryId))
            ModelState.AddModelError(nameof(Product.CategoryId), "Please choose an existing category.");
    }

    /// <summary>שומר תמונה שהועלתה (JPG/PNG/WEBP/GIF עד 2MB) בשם אקראי ומחזיר את הכתובת שלה.</summary>
    private async Task<string?> SaveImageAsync(IFormFile? file)
    {
        if (file == null || file.Length == 0) return null;
        var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!AllowedImageExtensions.Contains(ext))
        {
            ModelState.AddModelError("imageFile", "Only JPG, PNG, WEBP or GIF images are allowed.");
            return null;
        }
        if (file.Length > MaxImageBytes)
        {
            ModelState.AddModelError("imageFile", "The image must be smaller than 2 MB.");
            return null;
        }
        var folder = Path.Combine(_env.WebRootPath, "images", "uploads");
        Directory.CreateDirectory(folder);
        var fileName = $"{Guid.NewGuid():N}{ext}";
        await using var stream = System.IO.File.Create(Path.Combine(folder, fileName));
        await file.CopyToAsync(stream);
        return $"/images/uploads/{fileName}";
    }
}
