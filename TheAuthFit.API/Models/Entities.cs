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

    /// <summary>ACTIVE (default) | DEACTIVATED (soft block - reversible, e.g. a requested account
    /// closure or suspicious-but-unconfirmed activity: blocks login only) | BLACKLISTED (hard
    /// block - confirmed fraud/abuse: blocks both login and checkout). Changed only from the
    /// admin Users page - see Controllers/Admin/AdminUsersController.SetStatus.</summary>
    public string Status { get; set; } = "ACTIVE";
    /// <summary>Why an admin set the current (non-ACTIVE) status, shown back to other admins so
    /// the reason isn't lost. Null while Status is ACTIVE.</summary>
    public string? StatusReason { get; set; }
    public DateTime? StatusChangedAt { get; set; }
    /// <summary>Admin username who made the last status change (from the admin JWT's Name claim).</summary>
    public string? StatusChangedBy { get; set; }
}

public class UserAddress
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    /// <summary>Address type shown to the shopper - "Home" | "Work" | "Other" (free text, not an
    /// enum, so an older row or a value picked before this list existed still displays fine).</summary>
    public string? Label { get; set; }
    public string Line1 { get; set; } = default!;
    public string? Line2 { get; set; }
    /// <summary>A nearby, easy-to-spot reference point for the delivery rider (e.g. "Near City
    /// Mall" / "Opposite SBI Bank") - optional, shown on the shipping label alongside Line1/2.</summary>
    public string? Landmark { get; set; }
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
    /// <summary>SUPERADMIN, ADMIN - both satisfy the "AdminManage" policy (catalog, coupons,
    /// referral payouts, inventory adjustments). SUPPORT is a view-only role for the order/
    /// returns/reviews queues - satisfies "AdminOnly" but not "AdminManage". See Program.cs.
    /// INVENTORY_MANAGER is an older, currently-unused convention kept for compatibility.</summary>
    public string Role { get; set; } = "ADMIN"; // SUPERADMIN, ADMIN, SUPPORT, INVENTORY_MANAGER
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
    /// <summary>Set once AbandonedCartReminderService has sent the one reminder it ever sends
    /// for this cart's current contents - checked so a shopper never gets a second nudge for
    /// the same abandoned cart. See CartController.Link for how UserId gets set in the first
    /// place (carts start anonymous, keyed only by SessionId).</summary>
    public DateTime? ReminderSentAt { get; set; }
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
    /// <summary>Set once AdminOrdersController.IssueRefund has confirmed a real Razorpay refund
    /// for this (cancelled) order - RefundId being non-null blocks a second refund on the same
    /// order. Mirrors ReturnRequest's own RefundId/RefundedAmount/RefundedAt, but at the whole-
    /// order level rather than per returned item.</summary>
    public string? RefundId { get; set; }
    public decimal? RefundedAmount { get; set; }
    public DateTime? RefundedAt { get; set; }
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
    /// <summary>FAULTY, WRONG_ITEM, WRONG_SIZE, NOT_AS_DESCRIBED, CHANGED_MIND, OTHER - the
    /// last two were dropped from the dropdown/validation but old rows may still have them.</summary>
    public string Reason { get; set; } = default!;
    public string? Description { get; set; }
    /// <summary>PENDING, APPROVED, REJECTED, COMPLETED</summary>
    public string Status { get; set; } = "PENDING";
    public string? AdminNotes { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAt { get; set; }

    // Set only once AdminReturnsController.IssueRefund actually gets a successful response
    // back from Razorpay's Refund API - RefundId being non-null is what prevents a second
    // refund attempt on the same return request.
    public string? RefundId { get; set; }
    public decimal? RefundedAmount { get; set; }
    public DateTime? RefundedAt { get; set; }

    /// <summary>NOT_SCHEDULED, SCHEDULED, FAILED, PICKED_UP - set by AdminReturnsController the
    /// moment a return is approved (auto-triggers a Shiprocket reverse pickup from the order's
    /// own delivery address) and updated from there. See ShiprocketService.CreateReturnPickupAsync.</summary>
    public string PickupStatus { get; set; } = "NOT_SCHEDULED";
    public string? PickupShiprocketOrderId { get; set; }
    public string? PickupAwbCode { get; set; }
    public string? PickupCourierName { get; set; }
    public DateTime? PickupScheduledAt { get; set; }
    /// <summary>Set when the Shiprocket reverse-pickup call fails - approval itself still goes
    /// through, same fallback pattern as the forward-shipment Shiprocket call, and admin can
    /// retry from the Returns screen.</summary>
    public string? PickupError { get; set; }

    public List<ReturnRequestPhoto> Photos { get; set; } = new();
}

/// <summary>Optional photo evidence attached by the shopper when filing a return (e.g. proof
/// of damage, or of the wrong item/size arriving) - see ReturnsController.UploadPhoto. One row
/// per photo, same pattern as ProductImage.</summary>
public class ReturnRequestPhoto
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ReturnRequestId { get; set; }
    public ReturnRequest? ReturnRequest { get; set; }
    public string Url { get; set; } = default!;
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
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

/// <summary>One (user, product) pair the shopper has saved. Unique on the pair so re-clicking
/// the heart on a product they've already saved is a no-op rather than a duplicate row.</summary>
public class WishlistItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid ProductId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One (user, variant) subscription to a "notify me when back in stock" request. NotifiedAt
/// is set once NotificationService.NotifyBackInStockAsync has actually emailed this
/// subscriber, so a variant that fluctuates in and out of stock doesn't spam them on every
/// restock - AdminInventoryController.Adjust and AdminProductsController.Update clear it back
/// to null if the variant drops to zero again after notifying, re-arming the alert.
/// </summary>
public class StockAlert
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid VariantId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? NotifiedAt { get; set; }
}

/// <summary>
/// One (user, product, size, color) subscription for "let me know if this size/color
/// combination is ever added" - distinct from StockAlert, which requires a real ProductVariant
/// row to already exist (it only tracks restocks of something that was already sold at some
/// point). Created from the product page when a shopper picks a size that has no matching
/// variant row at all for the selected color - see ProductDetailComponent and
/// StockAlertsController.SubscribeVariantAvailability. Size is stored as its plain label (not
/// a SizeLookupId FK) because that's all the product detail page already has on hand; matched
/// back against the new variant's own SizeLookup.Label when AdminProductsController.Update
/// adds a variant for this exact product/size/color - see NotificationService.
/// NotifyVariantAvailableAsync. ColorLookupId is nullable (same as ProductVariant's) for a
/// product with no color variants at all.
/// </summary>
public class VariantAvailabilityAlert
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid ProductId { get; set; }
    public string Size { get; set; } = default!;
    public int? ColorLookupId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? NotifiedAt { get; set; }
}

/// <summary>
/// One row per Warning/Error/Critical logged anywhere in the API - written automatically by
/// Logging/DatabaseLoggerProvider, which taps into the same ILogger&lt;T&gt; every controller
/// and service already takes in its constructor. Nothing needs to call this directly: logging
/// normally (e.g. _logger.LogError(ex, "...")) is enough for it to show up here and on the
/// admin "System logs" page (AdminLogsController). Append-only and can grow large over time,
/// so it's pruned periodically rather than kept forever - see AdminLogsController.Clear.
/// </summary>
public class AppErrorLog
{
    public long Id { get; set; }
    public DateTime OccurredAt { get; set; } = DateTime.UtcNow;
    public string Level { get; set; } = default!;      // "Warning", "Error", "Critical"
    public string Category { get; set; } = default!;   // logger category - usually the logging class's full name
    public string Message { get; set; } = default!;
    public string? ExceptionType { get; set; }
    public string? StackTrace { get; set; }             // full exception text (ex.ToString()), not just stack frames
    public string? RequestPath { get; set; }
    public string? RequestMethod { get; set; }
}
