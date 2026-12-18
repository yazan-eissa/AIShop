// ======================================================================
// קובץ: Controllers/CheckoutController.cs
// Controller של התשלום. רק ללקוחות מחוברים ורק ב-HTTPS.
// הלוגיקה עצמה (מלאי אטומי, idempotency, תשלום) נמצאת ב-OrderService.
// ======================================================================

using System.Security.Claims;
using AIShop.Models;
using AIShop.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AIShop.Controllers;

[Authorize(Roles = Roles.Customer)]   // only registered customers can buy
[RequireHttps]                         // payment-related requests over HTTPS only
public class CheckoutController : Controller
{
    private readonly CartService _cart;
    private readonly OrderService _orders;

    /// <summary>מקבל את שירותי העגלה וההזמנות דרך Dependency Injection.</summary>
    public CheckoutController(CartService cart, OrderService orders)
    {
        _cart = cart;
        _orders = orders;
    }

    private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

    // GET /Checkout                          → checkout the cart
    // GET /Checkout?mode=buynow&productId=5  → "Buy Now" for one product
    /// <summary>GET /Checkout — מציג את דף התשלום (לעגלה או ל-Buy Now) ויוצר CheckoutId חדש לדף.</summary>
    [HttpGet]
    public async Task<IActionResult> Index(string mode = "cart", int? productId = null, int quantity = 1)
    {
        var vm = new CheckoutViewModel
        {
            CheckoutId = Guid.NewGuid().ToString(), // one id per checkout page → idempotent confirmation
            Mode = mode == "buynow" ? "buynow" : "cart",
            BuyNowProductId = productId,
            BuyNowQuantity = Math.Max(1, quantity),
        };

        var (lines, errors) = await _orders.PriceItemsAsync(await ItemsForAsync(vm));
        if (errors.Count > 0)
        {
            TempData["Error"] = string.Join(" ", errors);
            return vm.Mode == "buynow" && productId.HasValue
                ? RedirectToAction("Details", "Products", new { id = productId })
                : RedirectToAction("Index", "Cart");
        }

        vm.Lines = lines;
        vm.ExpectedTotal = vm.Total;
        return View(vm);
    }

    // POST /Checkout/Confirm  (Confirm Payment button)
    /// <summary>POST /Checkout/Confirm — מאמת את הטופס, יוצר הזמנה דרך OrderService ומפנה לדף ההזמנה (Post/Redirect/Get).</summary>
    [HttpPost, ValidateAntiForgeryToken]
    public async Task<IActionResult> Confirm(CheckoutViewModel vm)
    {
        var items = await ItemsForAsync(vm);

        if (!ModelState.IsValid)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return await Redisplay(vm, items, new());
        }

        var result = await _orders.PlaceOrderAsync(new PlaceOrderRequest(
            UserId, vm.CheckoutId, items, vm.ExpectedTotal, vm.ShippingAddress,
            new PaymentInput { CardholderName = vm.CardholderName, CardNumber = vm.CardNumber, Expiry = vm.Expiry, Cvv = vm.Cvv },
            ClearCartOnSuccess: vm.Mode == "cart"));

        if (result.Success)
        {
            TempData[result.AlreadyProcessed ? "Info" : "Success"] = result.AlreadyProcessed
                ? "This checkout was already confirmed. No second order was created and you were not charged again."
                : "Payment approved! Your order has been placed.";
            // Post/Redirect/Get: refreshing the next page cannot re-submit the payment.
            return RedirectToAction("Details", "Orders", new { id = result.OrderId });
        }

        Response.StatusCode = StatusCodes.Status409Conflict;
        return await Redisplay(vm, items, result.Errors);
    }

    /// <summary>מציג שוב את דף התשלום עם שגיאות ומחיר עדכני, ומנקה את מספר הכרטיס וה-CVV.</summary>
    private async Task<IActionResult> Redisplay(CheckoutViewModel vm, List<CheckoutItem> items, List<string> errors)
    {
        var (lines, priceErrors) = await _orders.PriceItemsAsync(items);
        vm.Lines = lines;
        vm.ExpectedTotal = vm.Total; // show the up-to-date total
        foreach (var e in errors.Concat(priceErrors).Distinct()) ModelState.AddModelError(string.Empty, e);

        // Never send card data back to the browser.
        ModelState.Remove(nameof(vm.CardNumber)); vm.CardNumber = "";
        ModelState.Remove(nameof(vm.Cvv)); vm.Cvv = "";
        ModelState.Remove(nameof(vm.ExpectedTotal));
        return View("Index", vm);
    }

    /// <summary>מחזיר את רשימת הפריטים לתשלום: מוצר אחד ב-Buy Now, או כל העגלה.</summary>
    private async Task<List<CheckoutItem>> ItemsForAsync(CheckoutViewModel vm)
    {
        if (vm.Mode == "buynow" && vm.BuyNowProductId.HasValue)
            return new() { new CheckoutItem(vm.BuyNowProductId.Value, Math.Max(1, vm.BuyNowQuantity)) };

        var lines = await _cart.GetLinesAsync();
        return lines.Select(l => new CheckoutItem(l.Product.Id, l.Quantity)).ToList();
    }
}
