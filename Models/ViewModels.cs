// ======================================================================
// קובץ: Models/ViewModels.cs
// ViewModels: מחלקות שמייצגות טפסים ודפים (ולא טבלאות), למשל טופס התשלום, ההתחברות וסינון הקטלוג.
// ======================================================================

using System.ComponentModel.DataAnnotations;
using AIShop.Services;

namespace AIShop.Models;

public class HomeViewModel
{
    public int ProductCount { get; set; }
    public List<(Category Category, int Count)> Categories { get; set; } = new();
    public List<Product> OnSale { get; set; } = new();
    public List<Product> Popular { get; set; } = new();
}

public class ProductListViewModel
{
    // filters (GET query string)
    public string? Q { get; set; }
    public int? CategoryId { get; set; }
    public decimal? MinPrice { get; set; }
    public decimal? MaxPrice { get; set; }
    public bool InStock { get; set; }
    public bool OnSale { get; set; }
    public string Sort { get; set; } = "name";

    // results
    public List<Product> Products { get; set; } = new();
    public List<Category> Categories { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

public class CheckoutViewModel
{
    [Required] public string CheckoutId { get; set; } = "";

    /// <summary>"cart" or "buynow"</summary>
    [Required] public string Mode { get; set; } = "cart";
    public int? BuyNowProductId { get; set; }
    public int BuyNowQuantity { get; set; } = 1;

    /// <summary>The total the customer saw; if the server's recalculated total differs, checkout stops.</summary>
    public decimal ExpectedTotal { get; set; }

    [Required(ErrorMessage = "Please enter a shipping address."), StringLength(300, MinimumLength = 5)]
    [Display(Name = "Shipping address")]
    public string ShippingAddress { get; set; } = "";

    [Required(ErrorMessage = "Please enter the cardholder name."), StringLength(80)]
    [Display(Name = "Cardholder name")]
    public string CardholderName { get; set; } = "";

    [Required(ErrorMessage = "Please enter a card number.")]
    [Display(Name = "Card number")]
    public string CardNumber { get; set; } = "";

    [Required(ErrorMessage = "Please enter the expiry date."), Display(Name = "Expiry (MM/YY)")]
    public string Expiry { get; set; } = "";

    [Required(ErrorMessage = "Please enter the CVV."), Display(Name = "CVV")]
    public string Cvv { get; set; } = "";

    // display only
    public List<CartLine> Lines { get; set; } = new();
    public decimal Total => Lines.Sum(l => l.LineTotal);
    public decimal TotalDiscount => Lines.Sum(l => l.Discount);
}

public class LoginViewModel
{
    [Required, EmailAddress] public string Email { get; set; } = "";
    [Required, DataType(DataType.Password)] public string Password { get; set; } = "";
    [Display(Name = "Remember me")] public bool RememberMe { get; set; }
    public string? ReturnUrl { get; set; }
}

public class RegisterViewModel
{
    [Required, StringLength(100, MinimumLength = 2), Display(Name = "Full name")]
    public string FullName { get; set; } = "";

    [Required, EmailAddress] public string Email { get; set; } = "";

    [Required, StringLength(100, MinimumLength = 8), DataType(DataType.Password)]
    public string Password { get; set; } = "";

    [Required, DataType(DataType.Password), Compare(nameof(Password), ErrorMessage = "The passwords do not match.")]
    [Display(Name = "Confirm password")]
    public string ConfirmPassword { get; set; } = "";

    public string? ReturnUrl { get; set; }
}

public class CustomerSummary
{
    public string Id { get; set; } = "";
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public DateTime RegisteredAt { get; set; }
    public int OrderCount { get; set; }
    public decimal TotalSpent { get; set; }
}

public class ConcurrencyDemoResult
{
    public string ProductName { get; set; } = "";
    public int StockBefore { get; set; }
    public int StockAfter { get; set; }
    public List<string> Attempts { get; set; } = new();
}
