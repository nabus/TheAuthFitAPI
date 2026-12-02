namespace TheAuthFit.API.Services;

/// <summary>
/// Shared IMemoryCache keys for the catalogue-wide product aggregates (rating stats,
/// bestseller ranking) computed in ProductsController. Kept here, rather than as private
/// consts on ProductsController, so the controllers that actually change the underlying data
/// - ReviewsController when a review is added/edited/deleted, AdminOrdersController when an
/// order's status changes - can evict the right entry immediately instead of waiting out the
/// TTL. Whoever changes the underlying data is responsible for calling
/// IMemoryCache.Remove(...) with the matching key right after SaveChangesAsync succeeds.
/// </summary>
public static class ProductAggregateCacheKeys
{
    public const string RatingStats = "products:rating-stats";
    public const string BestsellerIds = "products:bestseller-ids";
}
