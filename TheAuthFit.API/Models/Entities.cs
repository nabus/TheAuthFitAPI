namespace TheAuthFit.API.Models;

public class LookupType
{
    public int Id { get; set; }
    public string Code { get; set; } = default!;
    public string? Description { get; set; }
    public List<LookupValue> Values { get; set; } = new();
}

public class LookupValue
{
    public int Id { get; set; }
    public int LookupTypeId { get; set; }
    public LookupType? LookupType { get; set; }
    public string Code { get; set; } = default!;
    public string Label { get; set; } = default!;
    public int SortOrder { get; set; }
    public bool IsActive { get; set; } = true;
    /// <summary>Hex swatch color (e.g. "#0A0A0A"), only meaningful for COLOR lookup values.</summary>
    public string? SwatchHex { get; set; }
}

public class Brand
{
    public int Id { get; set; }
    public string Name { get; set; } = default!;
    public string? LogoUrl { get; set; }
    public bool IsActive { get; set; } = true;
}

public class Category
{
    public int Id { get; set; }
    public string Name { get; set; } = default!;
    public string Slug { get; set; } = default!;
    public int? ParentCategoryId { get; set; }
    public bool IsActive { get; set; } = true;
    public List<Product> Products { get; set; } = new();
}

public class Product
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Sku { get; set; } = default!;
    public string Name { get; set; } = default!;
    public string Slug { get; set; } = default!;
    public string? Description { get; set; }
    public int? BrandId { get; set; }
    public Brand? Brand { get; set; }
    public decimal BasePrice { get; set; }
    public decimal? DiscountPrice { get; set; }
    public decimal GstPercent { get; set; } = 5;
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public List<ProductImage> Images { get; set; } = new();
    public List<ProductVariant> Variants { get; set; } = new();
    /// <summary>
    /// Many-to-many, not a single category - lets one product (e.g. a unisex item) be
    /// tagged with multiple categories (Men AND Women) so it shows up correctly when a
    /// shopper browses either one.
    /// </summary>
    public List<Category> Categories { get; set; } = new();
}

public class ProductImage
{
    public int Id { get; set; }
    public Guid ProductId { get; set; }
    /// <summary>The "detail" crop (1200x1200 square) - shown on the product detail page.</summary>
    public string ImageUrl { get; set; } = default!;
    /// <summary>The "card" crop (800x1000, 4:5) - shown in product grid cards.</summary>
    public string CardUrl { get; set; } = default!;
    /// <summary>The "thumb" crop (300x300 square) - gallery thumbnail strip, admin preview.</summary>
    public string ThumbUrl { get; set; } = default!;
    public bool IsPrimary { get; set; }
    public int SortOrder { get; set; }
    /// <summary>
    /// Optional: tags this photo to a specific color variant. When the shopper clicks a
    /// color swatch on the product page, the gallery switches to images tagged with that
    /// color (falling back to the untagged/primary images if none are tagged).
    /// </summary>
    public int? ColorLookupId { get; set; }
    public LookupValue? ColorLookup { get; set; }
}

public class ProductVariant
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public int? SizeLookupId { get; set; }
    public LookupValue? SizeLookup { get; set; }
    public int? ColorLookupId { get; set; }
    public LookupValue? ColorLookup { get; set; }
    public string VariantSku { get; set; } = default!;
    public decimal? PriceOverride { get; set; }
    public int StockQty { get; set; }
    public int ReorderLevel { get; set; } = 5;
    public bool IsActive { get; set; } = true;
}

public class InventoryTransaction
{
    public long Id { get; set; }
    public Guid VariantId { get; set; }
    public int ChangeQty { get; set; }
    public string Reason { get; set; } = default!; // PURCHASE_ORDER, SALE, RETURN, ADJUSTMENT
    public string? ReferenceId { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Optional at signup - phone is the mandatory, OTP-verified identifier.</summary>
    public string? Email { get; set; }
    public string Phone { get; set; } = default!;
    public string? FullName { get; set; }
    public bool EmailVerified { get; set; }
    public bool PhoneVerified { get; set; }
    /// <summary>Optional, set by the shopper on My profile: MALE | FEMALE | OTHER. Null = not shared.</summary>
    public string? Gender { get; set; }
    public string? PasswordHash { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public bool IsActive { get; set; } = true;
    public List<UserAddress> Addresses { get; set; } = new();
    /// <summary>Refer & Earn: this user's own shareable code (e.g. "RAHUL4821"), generated
    /// lazily the first time they open the Refer & Earn page. Null until then.</summary>
    public string? ReferralCode { get; set; }
}

public class UserAddress
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string? Label { get; set; }
    public string Line1 { get; set; } = default!;
    public string? Line2 { get; set; }
    public string City { get; set; } = default!;
    public string State { get; set; } = default!;
    public string Pincode { get; set; } = default!;
    public string Country { get; set; } = "India";
    public bool IsDefault { get; set; }
}

public class OtpRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Target { get; set; } = default!;      // email or phone
    public string Channel { get; set; } = default!;     // EMAIL, SMS
    public string Purpose { get; set; } = default!;     // LOGIN, VERIFY_EMAIL, VERIFY_PHONE
    public string OtpHash { get; set; } = default!;
    public DateTime ExpiresAt { get; set; }
    public int Attempts { get; set; }
    public bool Consumed { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class AdminUser
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Username { get; set; } = default!;
    public string Email { get; set; } = default!;
    public string PasswordHash { get; set; } = default!;
    public string Role { get; set; } = "ADMIN"; // SUPERADMIN, ADMIN, INVENTORY_MANAGER
    public bool IsActive { get; set; } = true;
    public DateTime? LastLoginAt { get; set; }
}

public class Coupon
{
    public int Id { get; set; }
    public string Code { get; set; } = default!;
    public string? Description { get; set; }
    public string DiscountType { get; set; } = default!; // PERCENT, FLAT
    public decimal DiscountValue { get; set; }
    public decimal? MaxDiscountAmount { get; set; }
    public decimal MinOrderAmount { get; set; }
    public int? UsageLimitTotal { get; set; }
    public int UsageLimitPerUser { get; set; } = 1;
    public DateTime ValidFrom { get; set; }
    public DateTime ValidTo { get; set; }
    public bool IsActive { get; set; } = true;
}

public class CouponRedemption
{
    public long Id { get; set; }
    public int CouponId { get; set; }
    public Guid UserId { get; set; }
    public Guid? OrderId { get; set; }
    public DateTime RedeemedAt { get; set; } = DateTime.UtcNow;
}

public class Cart
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? UserId { get; set; }
    public string? SessionId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public List<CartItem> Items { get; set; } = new();
}

public class CartItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CartId { get; set; }
    public Guid VariantId { get; set; }
    public ProductVariant? Variant { get; set; }
    public int Quantity { get; set; } = 1;
    public DateTime AddedAt { get; set; } = DateTime.UtcNow;
}

public class Order
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string OrderNumber { get; set; } = default!;
    public Guid UserId { get; set; }
    public Guid ShippingAddressId { get; set; }
    public decimal Subtotal { get; set; }
    public decimal DiscountAmount { get; set; }
    public int? CouponId { get; set; }
    public decimal ShippingFee { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string Status { get; set; } = "PENDING_PAYMENT";
    public string PaymentStatus { get; set; } = "PENDING";
    public string? PaymentGateway { get; set; }
    public string? PaymentRefId { get; set; }
    public DateTime PlacedAt { get; set; } = DateTime.UtcNow;
    public string? CourierName { get; set; }
    public string? TrackingNumber { get; set; }
    public string? TrackingUrl { get; set; }
    public DateTime? ShippedAt { get; set; }
    public DateTime? DeliveredAt { get; set; }
    /// <summary>Shiprocket's own order id for this order, set once the shipment is created
    /// (when admin marks the order Packed) - kept so the order can be looked up or cancelled
    /// on Shiprocket's side later. Null until then.</summary>
    public string? ShiprocketOrderId { get; set; }
    /// <summary>Shiprocket's shipment id, used for the AWB-assign and pickup-generation calls
    /// that happen right after the order is created there.</summary>
    public string? ShiprocketShipmentId { get; set; }
    /// <summary>The referral code entered/prefilled at checkout, if any (uppercased). Carried
    /// from Checkout through to VerifyPayment, where the commission row actually gets created
    /// (only once payment succeeds) - see ReferralOrder.</summary>
    public string? ReferralCode { get; set; }
    public List<OrderItem> Items { get; set; } = new();
    public List<OrderStatusHistory> History { get; set; } = new();
}

public class OrderStatusHistory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public string Status { get; set; } = default!;
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class OrderItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Order? Order { get; set; }
    public Guid VariantId { get; set; }
    public string ProductNameSnapshot { get; set; } = default!;
    public string? SizeSnapshot { get; set; }
    public string? ColorSnapshot { get; set; }
    public decimal UnitPrice { get; set; }
    public int Quantity { get; set; }
    public decimal LineTotal { get; set; }
}

public class Country
{
    public int Id { get; set; }
    public string IsoCode { get; set; } = default!;   // "IN"
    public string Name { get; set; } = default!;       // "India"
    public string DialCode { get; set; } = default!;   // "+91"
    public string? FlagEmoji { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
}

public class ReturnRequest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Order? Order { get; set; }
    public Guid OrderItemId { get; set; }
    public OrderItem? OrderItem { get; set; }
    public Guid UserId { get; set; }
    /// <summary>FAULTY, WRONG_ITEM, WRONG_SIZE, NOT_AS_DESCRIBED, CHANGED_MIND, OTHER</summary>
    public string Reason { get; set; } = default!;
    public string? Description { get; set; }
    /// <summary>PENDING, APPROVED, REJECTED, COMPLETED</summary>
    public string Status { get; set; } = "PENDING";
    public string? AdminNotes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAt { get; set; }
}

public class NotificationLog
{
    public long Id { get; set; }
    public Guid? OrderId { get; set; }
    public string Channel { get; set; } = default!; // EMAIL, SMS
    public string Recipient { get; set; } = default!;
    public string Status { get; set; } = default!;  // SENT, FAILED
    public DateTime SentAt { get; set; } = DateTime.UtcNow;
}

public class ProductReview
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; }
    public Guid UserId { get; set; }
    public int Rating { get; set; }                 // 1-5
    public string? Comment { get; set; }
    public bool IsVisible { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UpdatedAt { get; set; }
    public List<ReviewImage> Images { get; set; } = new();
}

public class ReviewImage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ReviewId { get; set; }
    public string ImageUrl { get; set; } = default!;
    public string ThumbUrl { get; set; } = default!;
    public int SortOrder { get; set; }
}

public class ReferralBankDetail
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string AccountHolderName { get; set; } = default!;
    /// <summary>AES-GCM encrypted (see Services/BankDetailsCipher.cs) - never stored in the clear.</summary>
    public string AccountNumberEncrypted { get; set; } = default!;
    /// <summary>Last 4 digits only, kept unencrypted purely for display ("....4821").</summary>
    public string AccountNumberLast4 { get; set; } = default!;
    public string Ifsc { get; set; } = default!;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One commission record per order that was placed through a referral code. Created once
/// (in OrdersController.VerifyPayment, after payment succeeds) and then only ever transitions
/// PENDING -> CANCELLED (order returned/cancelled) or PENDING -> PAID (admin payout). Whether
/// the 7-day grace period after delivery has passed is computed at read time from the linked
/// Order's DeliveredAt, not stored here - see AdminReferralsController.
/// </summary>
public class ReferralOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrderId { get; set; }
    public Order? Order { get; set; }
    public Guid ReferrerUserId { get; set; }
    public Guid BuyerUserId { get; set; }
    public string Code { get; set; } = default!;
    /// <summary>The order's Subtotal at the time of purchase - the basis for both the 5%/10%
    /// threshold check and the commission amount itself.</summary>
    public decimal OrderValue { get; set; }
    public decimal CommissionRate { get; set; }
    public decimal CommissionAmount { get; set; }
    /// <summary>PENDING (awaiting delivery + grace period), CANCELLED (order returned/cancelled
    /// - note PaidAt may still be set here, meaning it was already paid out and needs clawing
    /// back), PAID.</summary>
    public string Status { get; set; } = "PENDING";
    public DateTime? PaidAt { get; set; }
    public string? PayoutReference { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
