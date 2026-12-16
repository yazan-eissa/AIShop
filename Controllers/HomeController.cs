using AIShop.Data;
using AIShop.Models;
using AIShop.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AIShop.Controllers;

public class HomeController : Controller
{
    private readonly AppDbContext _db;
    public HomeController(AppDbContext db) => _db = db;

    public async Task<IActionResult> Index()
    {
        var now = DateTime.Now;
        var categories = await _db.Categories
            .OrderBy(c => c.Name)
            .Select(c => new { Category = c, Count = c.Products.Count(p => !p.IsHidden && !p.IsDeleted) })
            .ToListAsync();

        var vm = new HomeViewModel
        {
            // Database-driven: changes when products are added, hidden or removed.
            ProductCount = await _db.Products.Visible().CountAsync(),
            Categories = categories.Select(x => (x.Category, x.Count)).ToList(),
            OnSale = await _db.Products.Visible().DiscountActiveAt(now).Include(p => p.Category).OrderBy(p => p.Name).Take(4).ToListAsync(),
            Popular = await _db.Products.Visible().Include(p => p.Category).OrderByPopularity().Take(4).ToListAsync(),
        };
        return View(vm);
    }

    /// <summary>Friendly page for HTTP status codes (404, 403, 400, ...).</summary>
    [Route("Home/Status/{code:int}")]
    public IActionResult Status(int code)
    {
        ViewData["Code"] = code;
        ViewData["Message"] = code switch
        {
            400 => "The request was not valid.",
            403 => "You do not have permission to access this page.",
            404 => "The page or product you are looking for does not exist.",
            405 => "This action is not allowed with this HTTP method.",
            _ => "Something went wrong.",
        };
        return View("Status");
    }

    public IActionResult Error()
    {
        ViewData["Code"] = 500;
        ViewData["Message"] = "An unexpected error occurred. Please try again.";
        return View("Status");
    }
}
