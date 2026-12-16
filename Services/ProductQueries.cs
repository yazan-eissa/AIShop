using AIShop.Models;

namespace AIShop.Services;

/// <summary>Reusable LINQ pieces that Oracle EF Core translates to SQL.</summary>
public static class ProductQueries
{
    /// <summary>Products a customer may see (not hidden and not removed).</summary>
    public static IQueryable<Product> Visible(this IQueryable<Product> q) =>
        q.Where(p => !p.IsHidden && !p.IsDeleted);

    /// <summary>Products with a discount active at <paramref name="now"/>.</summary>
    public static IQueryable<Product> DiscountActiveAt(this IQueryable<Product> q, DateTime now) =>
        q.Where(p => p.DiscountPrice != null && p.DiscountStart <= now && p.DiscountEnd >= now);

    /// <summary>Popularity = total quantity sold in successfully paid orders (any delivery status).</summary>
    public static IOrderedQueryable<Product> OrderByPopularity(this IQueryable<Product> q) =>
        q.OrderByDescending(p => p.OrderItems
                .Where(oi => oi.Order!.PaymentStatus == PaymentStatus.Paid)
                .Sum(oi => oi.Quantity))
         .ThenBy(p => p.Name);

    /// <summary>Sort/filter by the price the customer actually pays right now (discounted if active).</summary>
    public static IOrderedQueryable<Product> OrderByCurrentPrice(this IQueryable<Product> q, DateTime now, bool descending) =>
        descending
            ? q.OrderByDescending(p => p.DiscountPrice != null && p.DiscountStart <= now && p.DiscountEnd >= now ? p.DiscountPrice!.Value : p.Price)
            : q.OrderBy(p => p.DiscountPrice != null && p.DiscountStart <= now && p.DiscountEnd >= now ? p.DiscountPrice!.Value : p.Price);

    public static IQueryable<Product> CurrentPriceAtLeast(this IQueryable<Product> q, DateTime now, decimal min) =>
        q.Where(p => (p.DiscountPrice != null && p.DiscountStart <= now && p.DiscountEnd >= now ? p.DiscountPrice!.Value : p.Price) >= min);

    public static IQueryable<Product> CurrentPriceAtMost(this IQueryable<Product> q, DateTime now, decimal max) =>
        q.Where(p => (p.DiscountPrice != null && p.DiscountStart <= now && p.DiscountEnd >= now ? p.DiscountPrice!.Value : p.Price) <= max);
}
