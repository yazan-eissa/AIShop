// ======================================================================
// קובץ: Services/CartService.cs
// שירות העגלה: למשתמש מחובר העגלה נשמרת בטבלת CartItems, לאורח ב-Session.
// בהתחברות עגלת האורח מועברת למסד.
// ======================================================================

using System.Security.Claims;
using System.Text.Json;
using AIShop.Data;
using AIShop.Models;
using Microsoft.EntityFrameworkCore;

namespace AIShop.Services;

/// <summary>שורה בעגלה: מוצר וכמות, עם חישוב מחיר יחידה, הנחה וסה"כ.</summary>
public record CartLine(Product Product, int Quantity)
{
    public decimal UnitPrice => Product.CurrentPrice;
    public decimal Discount => (Product.Price - Product.CurrentPrice) * Quantity;
    public decimal LineTotal => UnitPrice * Quantity;
}

/// <summary>תוצאה של פעולה: הצליחה או נכשלה, עם הודעת שגיאה.</summary>
public record OpResult(bool Ok, string? Error = null)
{
    public static OpResult Success() => new(true);
    public static OpResult Fail(string error) => new(false, error);
}

/// <summary>
/// Logged-in users: cart rows in the database (CartItems table).
/// Guests: cart kept in the ASP.NET Core session (cookie id + server-side storage),
/// merged into the database cart when the guest logs in.
/// </summary>
public class CartService
{
    private const string SessionKey = "GuestCart";
    public const int MaxPerLine = 20;

    private readonly AppDbContext _db;
    private readonly IHttpContextAccessor _http;

    /// <summary>מקבל את המסד ואת ה-HttpContext (בשביל המשתמש וה-Session).</summary>
    public CartService(AppDbContext db, IHttpContextAccessor http)
    {
        _db = db;
        _http = http;
    }

    private string? UserId => _http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
    private ISession Session => _http.HttpContext!.Session;

    // ---------- session helpers ----------
    /// <summary>קורא את עגלת האורח מה-Session (JSON של מזהה מוצר → כמות).</summary>
    private Dictionary<int, int> ReadGuestCart()
    {
        var json = Session.GetString(SessionKey);
        return string.IsNullOrEmpty(json) ? new() : JsonSerializer.Deserialize<Dictionary<int, int>>(json) ?? new();
    }

    /// <summary>שומר את עגלת האורח ב-Session.</summary>
    private void WriteGuestCart(Dictionary<int, int> cart) =>
        Session.SetString(SessionKey, JsonSerializer.Serialize(cart));

    // ---------- queries ----------
    /// <summary>מחזיר את שורות העגלה עם פרטי המוצרים מהמסד.</summary>
    public async Task<List<CartLine>> GetLinesAsync()
    {
        if (UserId is { } uid)
        {
            var items = await _db.CartItems.Include(c => c.Product).ThenInclude(p => p!.Category)
                .Where(c => c.UserId == uid).OrderBy(c => c.AddedAt).ToListAsync();
            return items.Select(i => new CartLine(i.Product!, i.Quantity)).ToList();
        }

        var guest = ReadGuestCart();
        if (guest.Count == 0) return new();
        var ids = guest.Keys.ToList();
        var products = await _db.Products.Include(p => p.Category).Where(p => ids.Contains(p.Id)).ToListAsync();
        return products.Select(p => new CartLine(p, guest[p.Id])).ToList();
    }

    /// <summary>מחזיר את מספר היחידות בעגלה (למונה בתפריט).</summary>
    public async Task<int> CountAsync()
    {
        if (UserId is { } uid)
            return await _db.CartItems.Where(c => c.UserId == uid).SumAsync(c => (int?)c.Quantity) ?? 0;
        return ReadGuestCart().Values.Sum();
    }

    // ---------- commands ----------
    /// <summary>מוסיף מוצר לעגלה אחרי בדיקה שהוא זמין ושיש מספיק מלאי.</summary>
    public async Task<OpResult> AddAsync(int productId, int quantity)
    {
        if (quantity < 1) return OpResult.Fail("Quantity must be at least 1.");

        var product = await _db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId);
        if (product == null || product.IsDeleted || product.IsHidden)
            return OpResult.Fail("This product is not available.");
        if (product.Stock <= 0)
            return OpResult.Fail($"\"{product.Name}\" is out of stock.");

        int existing = await CurrentQuantityAsync(productId);
        int newQty = existing + quantity;
        if (newQty > product.Stock)
            return OpResult.Fail($"Only {product.Stock} unit(s) of \"{product.Name}\" are in stock (you already have {existing} in your cart).");
        if (newQty > MaxPerLine)
            return OpResult.Fail($"You can order at most {MaxPerLine} units of one product.");

        await SetQuantityInternalAsync(productId, newQty);
        return OpResult.Success();
    }

    /// <summary>מעדכן כמות בעגלה (0 = הסרה) בכפוף למלאי.</summary>
    public async Task<OpResult> UpdateAsync(int productId, int quantity)
    {
        if (quantity <= 0) { await RemoveAsync(productId); return OpResult.Success(); }

        var product = await _db.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Id == productId);
        if (product == null || product.IsDeleted || product.IsHidden)
            return OpResult.Fail("This product is no longer available. Please remove it from your cart.");
        if (quantity > product.Stock)
            return OpResult.Fail($"Only {product.Stock} unit(s) of \"{product.Name}\" are in stock.");
        if (quantity > MaxPerLine)
            return OpResult.Fail($"You can order at most {MaxPerLine} units of one product.");

        await SetQuantityInternalAsync(productId, quantity);
        return OpResult.Success();
    }

    /// <summary>מסיר מוצר מהעגלה.</summary>
    public async Task RemoveAsync(int productId)
    {
        if (UserId is { } uid)
        {
            await _db.CartItems.Where(c => c.UserId == uid && c.ProductId == productId).ExecuteDeleteAsync();
            return;
        }
        var cart = ReadGuestCart();
        cart.Remove(productId);
        WriteGuestCart(cart);
    }

    /// <summary>אחרי התחברות: מעביר את עגלת האורח מה-Session לטבלת CartItems.</summary>
    public async Task MergeGuestCartAsync(string userId)
    {
        var guest = ReadGuestCart();
        if (guest.Count == 0) return;

        var ids = guest.Keys.ToList();
        var products = await _db.Products.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id);
        var existing = await _db.CartItems.Where(c => c.UserId == userId).ToDictionaryAsync(c => c.ProductId);

        foreach (var (pid, qty) in guest)
        {
            if (!products.TryGetValue(pid, out var p) || !p.IsAvailable) continue;
            if (existing.TryGetValue(pid, out var row))
                row.Quantity = Math.Min(Math.Min(row.Quantity + qty, p.Stock), MaxPerLine);
            else
                _db.CartItems.Add(new CartItem { UserId = userId, ProductId = pid, Quantity = Math.Min(Math.Min(qty, p.Stock), MaxPerLine) });
        }
        await _db.SaveChangesAsync();
        Session.Remove(SessionKey);
    }

    /// <summary>מחזיר כמה יחידות מהמוצר כבר נמצאות בעגלה.</summary>
    private async Task<int> CurrentQuantityAsync(int productId)
    {
        if (UserId is { } uid)
            return await _db.CartItems.Where(c => c.UserId == uid && c.ProductId == productId)
                .Select(c => (int?)c.Quantity).FirstOrDefaultAsync() ?? 0;
        return ReadGuestCart().GetValueOrDefault(productId);
    }

    /// <summary>קובע את הכמות בעגלה (במסד או ב-Session).</summary>
    private async Task SetQuantityInternalAsync(int productId, int quantity)
    {
        if (UserId is { } uid)
        {
            var row = await _db.CartItems.FirstOrDefaultAsync(c => c.UserId == uid && c.ProductId == productId);
            if (row == null)
                _db.CartItems.Add(new CartItem { UserId = uid, ProductId = productId, Quantity = quantity });
            else
                row.Quantity = quantity;
            await _db.SaveChangesAsync();
            return;
        }
        var cart = ReadGuestCart();
        cart[productId] = quantity;
        WriteGuestCart(cart);
    }
}
