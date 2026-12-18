// ======================================================================
// קובץ: Services/OrderService.cs
// לוגיקת ה-Checkout: תמחור מחדש בשרת, הורדת מלאי אטומית בטרנזקציה,
// מניעת הזמנה כפולה (CheckoutId ייחודי) וביטול הורדת המלאי כשהתשלום נכשל.
// ======================================================================

using AIShop.Data;
using AIShop.Models;
using Microsoft.EntityFrameworkCore;
using Oracle.ManagedDataAccess.Client;

namespace AIShop.Services;

/// <summary>פריט לתשלום: מזהה מוצר וכמות.</summary>
public record CheckoutItem(int ProductId, int Quantity);

/// <summary>כל מה שצריך כדי ליצור הזמנה: לקוח, CheckoutId, פריטים, כתובת ופרטי תשלום.</summary>
public record PlaceOrderRequest(
    string UserId,
    string CheckoutId,
    List<CheckoutItem> Items,
    decimal? ExpectedTotal,
    string ShippingAddress,
    PaymentInput Payment,
    bool ClearCartOnSuccess);

/// <summary>תוצאת יצירת ההזמנה: הצלחה, מזהה ההזמנה, שגיאות, והאם כבר טופלה קודם.</summary>
public record PlaceOrderResult(bool Success, int? OrderId, List<string> Errors, bool AlreadyProcessed = false)
{
    public static PlaceOrderResult Fail(params string[] errors) => new(false, null, errors.ToList());
}

/// <summary>
/// Checkout logic. Guarantees:
///  1. Prices, discounts and stock are recalculated on the server (client values are never trusted).
///  2. Stock is checked and reduced atomically with a conditional UPDATE inside a transaction:
///        UPDATE "Products" SET "Stock" = "Stock" - :qty
///        WHERE "Id" = :id AND "Stock" >= :qty AND "IsHidden" = 0 AND "IsDeleted" = 0
///     If two customers buy the last unit at the same time, Oracle row-locks the row; the second UPDATE
///     re-evaluates the WHERE after the first commits, matches 0 rows, and that checkout is rejected.
///  3. A failed payment rolls the transaction back, so stock is never reduced.
///  4. The CheckoutId has a UNIQUE index, so repeating the same confirmation (double-click, refresh,
///     resubmit) can never create a second order or reduce stock twice.
/// </summary>
public class OrderService
{
    private readonly AppDbContext _db;
    private readonly PaymentSimulator _payments;
    private readonly ILogger<OrderService> _log;

    /// <summary>מקבל את המסד, סימולטור התשלום וה-Logger דרך Dependency Injection.</summary>
    public OrderService(AppDbContext db, PaymentSimulator payments, ILogger<OrderService> log)
    {
        _db = db;
        _payments = payments;
        _log = log;
    }

    /// <summary>קורא את המוצרים מהמסד ומחשב מחירים עדכניים; מחזיר שגיאות על מוצר שלא זמין או מלאי חסר.</summary>
    public async Task<(List<CartLine> Lines, List<string> Errors)> PriceItemsAsync(List<CheckoutItem> items)
    {
        var errors = new List<string>();
        var lines = new List<CartLine>();
        if (items.Count == 0) { errors.Add("There is nothing to check out."); return (lines, errors); }

        var ids = items.Select(i => i.ProductId).Distinct().ToList();
        var products = await _db.Products.AsNoTracking().Include(p => p.Category)
            .Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id);

        foreach (var item in items)
        {
            if (!products.TryGetValue(item.ProductId, out var p) || p.IsDeleted || p.IsHidden)
            { errors.Add("One of the products is no longer available. Please update your cart."); continue; }
            if (item.Quantity < 1)
            { errors.Add($"Invalid quantity for \"{p.Name}\"."); continue; }
            if (p.Stock == 0)
                errors.Add($"\"{p.Name}\" is out of stock.");
            else if (item.Quantity > p.Stock)
                errors.Add($"You asked for {item.Quantity} × \"{p.Name}\" but only {p.Stock} are in stock.");
            lines.Add(new CartLine(p, item.Quantity));
        }
        return (lines, errors);
    }

    /// <summary>יוצר הזמנה: idempotency → תמחור → ולידציה → טרנזקציה (UPDATE מותנה למלאי, חיוב, שמירה) → COMMIT או ROLLBACK.</summary>
    public async Task<PlaceOrderResult> PlaceOrderAsync(PlaceOrderRequest req)
    {
        // ---- 0. Idempotency: was this checkout already completed? ----
        var existing = await FindByCheckoutIdAsync(req.CheckoutId, req.UserId);
        if (existing != null) return new PlaceOrderResult(true, existing, new(), AlreadyProcessed: true);

        if (string.IsNullOrWhiteSpace(req.ShippingAddress) || req.ShippingAddress.Trim().Length < 5)
            return PlaceOrderResult.Fail("Please enter a full shipping address.");

        // ---- 1. Re-price on the server ----
        var (lines, errors) = await PriceItemsAsync(req.Items);
        if (errors.Count > 0) return new PlaceOrderResult(false, null, errors);

        decimal total = lines.Sum(l => l.LineTotal);
        if (req.ExpectedTotal.HasValue && req.ExpectedTotal.Value != total)
            return PlaceOrderResult.Fail(
                $"Prices or discounts changed since you opened the checkout page. The new total is ${total:N2}. Please review and confirm again.");

        // ---- 2. Validate payment input (nothing is touched yet) ----
        var paymentErrors = _payments.Validate(req.Payment);
        if (paymentErrors.Count > 0) return new PlaceOrderResult(false, null, paymentErrors);

        // ---- 3. Transaction: reserve stock → charge → create order ----
        await using var tx = await _db.Database.BeginTransactionAsync();
        try
        {
            // Lock rows in a fixed order (by Id) to avoid deadlocks between concurrent checkouts.
            foreach (var line in lines.OrderBy(l => l.Product.Id))
            {
                int pid = line.Product.Id, qty = line.Quantity;
                int updated = await _db.Products
                    .Where(p => p.Id == pid && p.Stock >= qty && !p.IsHidden && !p.IsDeleted)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Stock, p => p.Stock - qty));

                if (updated == 0)
                {
                    await tx.RollbackAsync();
                    return PlaceOrderResult.Fail(
                        $"Sorry, \"{line.Product.Name}\" was just bought by another customer and there is not enough stock left. Your card was not charged.");
                }
            }

            var payment = _payments.Charge(req.Payment, total);
            if (!payment.Approved)
            {
                await tx.RollbackAsync(); // stock reservation is undone
                return PlaceOrderResult.Fail(payment.Message + " No order was created and stock was not changed.");
            }

            var order = new Order
            {
                UserId = req.UserId,
                CheckoutId = req.CheckoutId,
                CreatedAt = DateTime.Now,
                Total = total,
                Status = OrderStatus.Pending,
                PaymentStatus = PaymentStatus.Paid,
                ShippingAddress = req.ShippingAddress.Trim(),
                CardLast4 = payment.Last4,
                Items = lines.Select(l => new OrderItem
                {
                    ProductId = l.Product.Id,
                    ProductName = l.Product.Name,
                    Quantity = l.Quantity,
                    UnitPrice = l.UnitPrice,
                    OriginalUnitPrice = l.Product.Price,
                }).ToList(),
            };
            _db.Orders.Add(order);
            await _db.SaveChangesAsync(); // a duplicate CheckoutId fails here (ORA-00001)

            if (req.ClearCartOnSuccess)
            {
                var boughtIds = lines.Select(l => l.Product.Id).ToList();
                await _db.CartItems.Where(c => c.UserId == req.UserId && boughtIds.Contains(c.ProductId))
                    .ExecuteDeleteAsync();
            }

            await tx.CommitAsync();
            _log.LogInformation("Order {OrderId} created for checkout {CheckoutId}", order.Id, req.CheckoutId);
            return new PlaceOrderResult(true, order.Id, new());
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            // The same checkout was confirmed twice at the same moment; the other request won.
            await tx.RollbackAsync();
            _db.ChangeTracker.Clear();
            var id = await FindByCheckoutIdAsync(req.CheckoutId, req.UserId);
            return id != null
                ? new PlaceOrderResult(true, id, new(), AlreadyProcessed: true)
                : PlaceOrderResult.Fail("This checkout could not be completed. Please try again.");
        }
    }

    /// <summary>מחפש הזמנה קיימת עם אותו CheckoutId (לזיהוי שליחה כפולה).</summary>
    private Task<int?> FindByCheckoutIdAsync(string checkoutId, string userId) =>
        _db.Orders.Where(o => o.CheckoutId == checkoutId && o.UserId == userId)
            .Select(o => (int?)o.Id).FirstOrDefaultAsync();

    /// <summary>בודק אם השגיאה היא ORA-00001 (הפרת אינדקס ייחודי).</summary>
    private static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is OracleException { Number: 1 }; // ORA-00001: unique constraint violated
}
