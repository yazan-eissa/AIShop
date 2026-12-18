// ======================================================================
// קובץ: Controllers/OrdersController.cs
// Controller של "ההזמנות שלי" ללקוח המחובר.
// ======================================================================

using System.Security.Claims;
using AIShop.Data;
using AIShop.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIShop.Controllers;

[Authorize(Roles = Roles.Customer)]
public class OrdersController : Controller
{
    private readonly AppDbContext _db;
    /// <summary>מקבל את ה-DbContext דרך Dependency Injection.</summary>
    public OrdersController(AppDbContext db) => _db = db;

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    /// <summary>מציג רק את ההזמנות של הלקוח המחובר.</summary>
    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var orders = await _db.Orders.Include(o => o.Items)
            .Where(o => o.UserId == UserId)              // only the current customer's orders
            .OrderByDescending(o => o.CreatedAt)
            .ToListAsync();
        return View(orders);
    }

    /// <summary>פרטי הזמנה: 404 אם לא קיימת, 403 אם היא של לקוח אחר.</summary>
    [HttpGet]
    public async Task<IActionResult> Details(int id)
    {
        var order = await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id);
        if (order == null) return NotFound();          // 404
        if (order.UserId != UserId) return Forbid();    // 403: another customer's order
        return View(order);
    }
}
