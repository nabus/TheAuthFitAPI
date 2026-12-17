namespace TheAuthFit.API.Services;

/// <summary>
/// Loyalty tiers (Bronze/Silver/Gold), computed purely from a customer's lifetime spend -
/// never stored, so it's always current, same philosophy as AdminUsersController.ComputeSegment
/// (whose "VIP" segment uses the same lifetime-spend definition: sum of a user's Orders.TotalAmount
/// where PaymentStatus == "SUCCESS"). Centralized here as the single source of truth so
/// OrdersController (shipping override + points multiplier) and LoyaltyController (badge shown
/// to the shopper) can never drift apart on the thresholds or perks.
/// </summary>
public static class LoyaltyTierService
{
    public const decimal SilverThreshold = 20000m;
    public const decimal GoldThreshold = 35000m;
    public const decimal SilverPointsMultiplier = 1.25m;
    public const decimal GoldPointsMultiplier = 1.5m;

    public static string ComputeTier(decimal lifetimeSpend) =>
        lifetimeSpend >= GoldThreshold ? "GOLD" :
        lifetimeSpend >= SilverThreshold ? "SILVER" : "BRONZE";

    public static decimal PointsMultiplierFor(string tier) => tier switch
    {
        "GOLD" => GoldPointsMultiplier,
        "SILVER" => SilverPointsMultiplier,
        _ => 1m
    };

    /// <summary>Silver and Gold always ship free, regardless of the usual cart-value threshold
    /// (OrdersController.ShippingThreshold) - Bronze still pays the normal flat fee below it.</summary>
    public static bool AlwaysFreeShipping(string tier) => tier is "GOLD" or "SILVER";
}
