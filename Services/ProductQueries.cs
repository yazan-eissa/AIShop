// ======================================================================
// קובץ: Services/ProductQueries.cs
// שאילתות LINQ משותפות למוצרים, ש-EF Core מתרגם ל-SQL של Oracle.
// ======================================================================

using AIShop.Models;

namespace AIShop.Services;

/// <summary>Reusable LINQ pieces that Oracle EF Core translates to SQL.</summary>
public static class ProductQueries
{
    /// <summary>מוצרים שהלקוח רשאי לראות: לא מוסתרים ולא נמחקים.</summary>
    public static IQueryable<Product> Visible(this IQueryable<Product> q) =>
        q.Where(p => !p.IsHidden && !p.IsDeleted);

    /// <summary>מוצרים שיש להם הנחה פעילה ברגע הנתון.</summary>
    public static IQueryable<Product> DiscountActiveAt(this IQueryable<Product> q, DateTime now) =>
        q.Where(p => p.DiscountPrice != null && p.DiscountStart <= now && p.DiscountEnd >= now);

    /// <summary>מיון לפי פופולריות: סך היחידות שנמכרו בהזמנות ששולמו.</summary>
    public static IOrderedQueryable<Product> OrderByPopularity(this IQueryable<Product> q) =>
        q.OrderByDescending(p => p.OrderItems
                .Where(oi => oi.Order!.PaymentStatus == PaymentStatus.Paid)
                .Sum(oi => oi.Quantity))
         .ThenBy(p => p.Name);

    /// <summary>מיון לפי המחיר שהלקוח משלם בפועל (אחרי הנחה).</summary>
    public static IOrderedQueryable<Product> OrderByCurrentPrice(this IQueryable<Product> q, DateTime now, bool descending) =>
        descending
            ? q.OrderByDescending(p => p.DiscountPrice != null && p.DiscountStart <= now && p.DiscountEnd >= now ? p.DiscountPrice!.Value : p.Price)
            : q.OrderBy(p => p.DiscountPrice != null && p.DiscountStart <= now && p.DiscountEnd >= now ? p.DiscountPrice!.Value : p.Price);

    /// <summary>סינון: מחיר נוכחי גדול או שווה למינימום.</summary>
    public static IQueryable<Product> CurrentPriceAtLeast(this IQueryable<Product> q, DateTime now, decimal min) =>
        q.Where(p => (p.DiscountPrice != null && p.DiscountStart <= now && p.DiscountEnd >= now ? p.DiscountPrice!.Value : p.Price) >= min);

    /// <summary>סינון: מחיר נוכחי קטן או שווה למקסימום.</summary>
    public static IQueryable<Product> CurrentPriceAtMost(this IQueryable<Product> q, DateTime now, decimal max) =>
        q.Where(p => (p.DiscountPrice != null && p.DiscountStart <= now && p.DiscountEnd >= now ? p.DiscountPrice!.Value : p.Price) <= max);
}
