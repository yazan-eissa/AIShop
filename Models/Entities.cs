// ======================================================================
// קובץ: Models/Entities.cs
// הישויות (Model) שנשמרות ב-Oracle: מוצר, קטגוריה, משתמש, עגלה, הזמנה ופריט בהזמנה.
// ======================================================================

using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.AspNetCore.Identity;

namespace AIShop.Models;

public static class Roles
{
    public const string Admin = "Admin";
    public const string Customer = "Customer";
}

public class ApplicationUser : IdentityUser
{
    [Required, StringLength(100)]
    public string FullName { get; set; } = "";

    public DateTime RegisteredAt { get; set; } = DateTime.Now;

    public List<Order> Orders { get; set; } = new();
}

public class Category
{
    public int Id { get; set; }

    [Required, StringLength(60)]
    public string Name { get; set; } = "";

    [StringLength(300)]
    public string? Description { get; set; }

    public List<Product> Products { get; set; } = new();
}

public class Product : IValidatableObject
{
    public int Id { get; set; }

    [Required, StringLength(120)]
    public string Name { get; set; } = "";

    [Required, StringLength(2000)]
    public string Description { get; set; } = "";

    [StringLength(500), Display(Name = "Image URL")]
    public string? ImageUrl { get; set; }

    [Display(Name = "Category")]
    [Range(1, int.MaxValue, ErrorMessage = "Please choose a category.")]
    public int CategoryId { get; set; }
    public Category? Category { get; set; }

    [Range(0.01, 1_000_000, ErrorMessage = "Price must be between 0.01 and 1,000,000.")]
    [Column(TypeName = "NUMBER(10,2)")]
    public decimal Price { get; set; }

    /// <summary>Never negative: enforced by validation, a DB CHECK constraint and conditional updates.</summary>
    [Range(0, 1_000_000, ErrorMessage = "Stock quantity cannot be negative.")]
    [Display(Name = "Stock quantity")]
    public int Stock { get; set; }

    /// <summary>Simple text field: "Key: Value" lines. Used by the catalog page and the AI assistant.</summary>
    [StringLength(2000)]
    public string? Specifications { get; set; }

    // ---- Discount (max 7 days) ----
    [Column(TypeName = "NUMBER(10,2)")]
    [Display(Name = "Discounted price")]
    public decimal? DiscountPrice { get; set; }

    [Display(Name = "Discount start")]
    public DateTime? DiscountStart { get; set; }

    [Display(Name = "Discount end")]
    public DateTime? DiscountEnd { get; set; }

    // ---- Visibility ----
    /// <summary>Hidden by admin: not shown in catalog/AI, can be un-hidden.</summary>
    public bool IsHidden { get; set; }

    /// <summary>Removed by admin (soft delete) so that previous orders keep their reference.</summary>
    public bool IsDeleted { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public List<OrderItem> OrderItems { get; set; } = new();

    // ---- Helpers (not stored) ----
    [NotMapped]
    public bool HasActiveDiscount =>
        DiscountPrice.HasValue && DiscountStart.HasValue && DiscountEnd.HasValue &&
        DiscountStart.Value <= DateTime.Now && DateTime.Now <= DiscountEnd.Value;

    [NotMapped]
    public decimal CurrentPrice => HasActiveDiscount ? DiscountPrice!.Value : Price;

    [NotMapped]
    public bool IsAvailable => !IsHidden && !IsDeleted && Stock > 0;

    /// <summary>ולידציה של ההנחה: מחיר מוזל בין 0 למחיר הרגיל, סיום אחרי התחלה, ולכל היותר 7 ימים.</summary>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        bool anyDiscountField = DiscountPrice.HasValue || DiscountStart.HasValue || DiscountEnd.HasValue;
        if (!anyDiscountField) yield break;

        if (!DiscountPrice.HasValue || !DiscountStart.HasValue || !DiscountEnd.HasValue)
        {
            yield return new ValidationResult("A discount needs a discounted price, a start date and an end date.",
                new[] { nameof(DiscountPrice), nameof(DiscountStart), nameof(DiscountEnd) });
            yield break;
        }
        if (DiscountPrice <= 0 || DiscountPrice >= Price)
            yield return new ValidationResult("The discounted price must be greater than 0 and lower than the regular price.",
                new[] { nameof(DiscountPrice) });
        if (DiscountEnd <= DiscountStart)
            yield return new ValidationResult("The discount end must be after its start.", new[] { nameof(DiscountEnd) });
        else if (DiscountEnd.Value - DiscountStart.Value > TimeSpan.FromDays(7))
            yield return new ValidationResult("A discount can last at most 7 days.", new[] { nameof(DiscountEnd) });
    }
}

/// <summary>Cart of a logged-in user (guests keep their cart in the session).</summary>
public class CartItem
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }

    public int ProductId { get; set; }
    public Product? Product { get; set; }

    [Range(1, 100)]
    public int Quantity { get; set; }

    public DateTime AddedAt { get; set; } = DateTime.Now;
}

public enum OrderStatus { Pending = 0, Processing = 1, Shipped = 2, Delivered = 3 }

public enum PaymentStatus { Paid = 0, Failed = 1, Refunded = 2 }

public class Order
{
    public int Id { get; set; }

    [Required]
    public string UserId { get; set; } = "";
    public ApplicationUser? User { get; set; }

    /// <summary>Unique per checkout page. A unique index makes repeated confirmations idempotent.</summary>
    [Required, StringLength(36)]
    public string CheckoutId { get; set; } = "";

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    [Column(TypeName = "NUMBER(12,2)")]
    public decimal Total { get; set; }

    public OrderStatus Status { get; set; } = OrderStatus.Pending;
    public PaymentStatus PaymentStatus { get; set; } = PaymentStatus.Paid;

    [Required, StringLength(300)]
    public string ShippingAddress { get; set; } = "";

    /// <summary>Only the last 4 digits are kept; full card numbers and CVV are never stored.</summary>
    [StringLength(4)]
    public string? CardLast4 { get; set; }

    public List<OrderItem> Items { get; set; } = new();
}

public class OrderItem
{
    public int Id { get; set; }

    public int OrderId { get; set; }
    public Order? Order { get; set; }

    public int ProductId { get; set; }
    public Product? Product { get; set; }

    /// <summary>Snapshot so that history stays correct even if the product is edited or removed.</summary>
    [Required, StringLength(120)]
    public string ProductName { get; set; } = "";

    [Column(TypeName = "NUMBER(10,2)")]
    public decimal UnitPrice { get; set; }

    [Column(TypeName = "NUMBER(10,2)")]
    public decimal OriginalUnitPrice { get; set; }

    public int Quantity { get; set; }

    [NotMapped]
    public decimal LineTotal => UnitPrice * Quantity;
}
