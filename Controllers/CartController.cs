using AIShop.Services;
using Microsoft.AspNetCore.Mvc;

namespace AIShop.Controllers;

/// <summary>Guests and customers can use the cart; checkout itself requires login.</summary>
public class CartController : Controller
{
    private readonly CartService _cart;
    public CartController(CartService cart) => _cart = cart;

    [HttpGet]
    public async Task<IActionResult> Index()
    {
        var lines = await _cart.GetLinesAsync();
        // Warn about items that became unavailable or exceed stock since they were added.
        var warnings = new List<string>();
        foreach (var l in lines)
        {
            if (l.Product.IsDeleted || l.Product.IsHidden) warnings.Add($"\"{l.Product.Name}\" is no longer available.");
            else if (l.Product.Stock == 0) warnings.Add($"\"{l.Product.Name}\" is now out of stock.");
            else if (l.Quantity > l.Product.Stock) warnings.Add($"Only {l.Product.Stock} unit(s) of \"{l.Product.Name}\" are left.");
        }
        ViewBag.Warnings = warnings;
        return View(lines);
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(int productId, int quantity = 1, string? returnUrl = null)
    {
        var result = await _cart.AddAsync(productId, quantity);
        if (result.Ok) TempData["Success"] = "Added to your cart.";
        else TempData["Error"] = result.Error;

        if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl)) return LocalRedirect(returnUrl);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(int productId, int quantity)
    {
        var result = await _cart.UpdateAsync(productId, quantity);
        if (!result.Ok) TempData["Error"] = result.Error;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Remove(int productId)
    {
        await _cart.RemoveAsync(productId);
        TempData["Success"] = "Item removed.";
        return RedirectToAction(nameof(Index));
    }

    /// <summary>JSON endpoint used by the navbar badge.</summary>
    [HttpGet]
    public async Task<IActionResult> Count() => Json(new { count = await _cart.CountAsync() });
}
