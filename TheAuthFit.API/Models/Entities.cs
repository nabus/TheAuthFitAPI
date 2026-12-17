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
    /// <summary>Free text, e.g. "95% Cotton, 5% Elastane - Machine wash cold" - shown in its own
    /// "Fabric & Care" section on the product page, near the description. Null/empty hides that
    /// section entirely rather than showing an empty heading.</summary>
    public string? FabricDetails { get; set; }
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

/// <summary>Admin-curated "Frequently bought together" pairing - one row per (ProductId,
/// PairedProductId). Deliberately not inferred from order history - an admin picks these by
/// hand on the product's edit page (see AdminProductPairingsController).</summary>
public class ProductPairing
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; }
    public Product? Product { get; set; }
    public Guid PairedProductId { get; set; }
    public Product? PairedProduct { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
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
    /// <summary>When true, a shopper can still add this variant to cart/checkout even at
    /// StockQty &lt;= 0 - see CartController.AddItem and OrdersController's stock gates. Stock
    /// is allowed to go negative for a preorder sale (see OrdersController's decrement loop),
    /// which self-corrects the moment the admin logs the next restock.</summary>
    public bool AllowPreorder { get; set; } = false;
    /// <summary>Shopper-facing estimate shown next to the "Pre-order" button, e.g. "Ships in
    /// 2-3 weeks" - free text, not a date, since admins rarely know the exact restock day.</summary>
    public string? PreorderEta { get; set; }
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
    /// <summary>Set from the Notification preferences panel on My profile. Checked by
    /// AbandonedCartReminderService before it emails this user about a cart they left behind -
    /// does not affect transactional emails (order confirmation/shipped/delivered/refund),
    /// which are never optional.</summary>
    public bool AbandonedCartEmailOptOut { get; set; } = false;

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
    /// <summary>Shiprocket's own last-reported status string, verbatim (e.g. "OUT FOR DELIVERY",
    /// "RTO INITIATED", "AWB ASSIGNED") - unlike Status above, which only moves through our own
    /// coarse pipeline (PACKED/SHIPPED/DELIVERED/CANCELLED/RETURNED), this is never collapsed or
    /// discarded, so the admin Shipments page can show Shiprocket's own wording even for events
    /// that don't move the coarse pipeline forward. Set by both the Shiprocket webhook
    /// (WebhooksController) and the manual "refresh" button (AdminShipmentsController).</summary>
    public string? ShiprocketStatus { get; set; }
    /// <summary>When ShiprocketStatus was last updated - from a webhook event or a manual
    /// refresh - so the admin UI can show "last checked" alongside the status itself.</summary>
    public DateTime? ShiprocketStatusUpdatedAt { get; set; }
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
    /// <summary>Loyalty points this order redeemed at checkout, already folded into
    /// DiscountAmount above - kept separately so VerifyPayment can record the matching
    /// LoyaltyTransaction (REDEEMED) once payment actually succeeds, same timing as
    /// CouponId/CouponRedemption. 0 for an order that redeemed no points.</summary>
    public int PointsRedeemed { get; set; }
    /// <summary>Gift card/store credit applied as a checkout discount, already folded into
    /// DiscountAmount above - kept separately so VerifyPayment can record the matching
    /// GiftCardTransaction (REDEEMED) once payment actually succeeds, same timing as
    /// CouponId/PointsRedeemed. Null/0 for an order that redeemed no gift card.</summary>
    public Guid? GiftCardId { get; set; }
    public decimal GiftCardAmountRedeemed { get; set; }
    public List<OrderItem> Items { get; set; } = new();
    public List<OrderStatusHistory> History { get; set; } = new();
}

/// <summary>
/// A gift card / store credit code. Created either by a customer purchasing one on the
/// storefront (Status starts PENDING_PAYMENT, flips to ACTIVE once Razorpay confirms payment -
/// see GiftCardsController) or by an admin issuing store credit directly (Status is ACTIVE
/// immediately, SourceOrderId/PurchasedByUserId are null). Balance is always the SUM of this
/// card's GiftCardTransaction rows, never a cached column (same append-only-ledger pattern as
/// InventoryTransaction/LoyaltyTransaction) - InitialValue is kept only as a display label for
/// "originally worth Rs. X", never read for balance math.
/// </summary>
public class GiftCard
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Code { get; set; } = default!;
    public decimal InitialValue { get; set; }
    public string Status { get; set; } = "PENDING_PAYMENT"; // PENDING_PAYMENT, ACTIVE, DISABLED
    public Guid? PurchasedByUserId { get; set; }
    public string? RecipientEmail { get; set; }
    public string? RecipientName { get; set; }
    public string? SenderName { get; set; }
    public string? Message { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public string? PaymentRefId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Gift card ledger - one row per issue/redeem/refund/manual adjustment. Type is ISSUED
/// (positive, written once payment succeeds - or immediately for an admin-issued card),
/// REDEEMED (negative, applied as a checkout discount - see OrdersController.VerifyPayment),
/// REFUNDED (positive, e.g. an order that used gift card balance was later cancelled and the
/// amount is credited back), or ADJUSTED (either sign, manual admin correction).
/// </summary>
public class GiftCardTransaction
{
    public long Id { get; set; }
    public Guid GiftCardId { get; set; }
    public Guid? OrderId { get; set; }
    public string Type { get; set; } = default!;
    public decimal Amount { get; set; }
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Newsletter opt-in list - deliberately separate from AppUser (a subscriber doesn't need an
/// account, and a customer account doesn't imply a newsletter opt-in either). UnsubscribeToken
/// is an opaque value placed in every marketing email's unsubscribe link so a recipient can opt
/// out with one click, with no login and no guessable id.
/// </summary>
public class NewsletterSubscriber
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Email { get; set; } = default!;
    public string Status { get; set; } = "SUBSCRIBED"; // SUBSCRIBED, UNSUBSCRIBED
    public string UnsubscribeToken { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime SubscribedAt { get; set; } = DateTime.UtcNow;
    public DateTime? UnsubscribedAt { get; set; }
}

/// <summary>
/// An admin-composed marketing email - created as DRAFT, then sent once to either every
/// SUBSCRIBERS row (Status=SUBSCRIBED) or every ALL_CUSTOMERS account with a known email (see
/// AdminCampaignsController.Send). RecipientCount/FailedCount are only meaningful once Status is
/// SENT - a failure sending to one recipient doesn't stop the rest (same "one bad row shouldn't
/// block everything else" philosophy as the low-stock admin digest).
/// </summary>
public class MarketingCampaign
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Subject { get; set; } = default!;
    public string Body { get; set; } = default!; // HTML
    public string Audience { get; set; } = "SUBSCRIBERS"; // SUBSCRIBERS, ALL_CUSTOMERS
    public string Status { get; set; } = "DRAFT"; // DRAFT, SENDING, SENT
    public int RecipientCount { get; set; }
    public int FailedCount { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? SentAt { get; set; }
}

/// <summary>
/// A blog article or lookbook feature (Category distinguishes the two - they share the exact
/// same editorial model, just displayed slightly differently on the storefront). Created as
/// DRAFT and only visible on the public site once Status flips to PUBLISHED (see
/// AdminBlogController.Publish) - PublishedAt is set then, not at CreatedAt, so the public list's
/// "newest first" ordering reflects when a post actually went live, not when it was drafted.
/// </summary>
public class BlogPost
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = default!;
    public string Slug { get; set; } = default!;
    public string? Excerpt { get; set; }
    public string Body { get; set; } = default!; // HTML
    public string? CoverImageUrl { get; set; }
    public string Category { get; set; } = "BLOG"; // BLOG, LOOKBOOK
    public string Status { get; set; } = "DRAFT"; // DRAFT, PUBLISHED
    public string? AuthorName { get; set; }
    public string? Tags { get; set; } // comma-separated, simple free text
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? PublishedAt { get; set; }
}

/// <summary>
/// A feature flag / A/B experiment definition. Variants and Weights are parallel comma-
/// separated lists (e.g. "control,variant-a" / "50,50") rather than a child table or JSON column
/// - simplest thing that works for a handful of variants per flag, parsed by
/// FeatureFlagsController.ParseVariants. A plain on/off flag is just a 1-variant flag
/// ("control"/"100") whose Enabled bool is the only thing that matters; a true A/B test has 2+
/// variants and Enabled is always true (Enabled=false always short-circuits to the first variant
/// regardless of assignment, i.e. a kill switch). Once a subject is bucketed into a variant (see
/// FeatureFlagAssignment), that assignment is sticky even if Variants/Weights are edited
/// afterward - editing an in-flight experiment's weights only affects new subjects.
/// </summary>
public class FeatureFlag
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Key { get; set; } = default!;
    public string? Description { get; set; }
    public bool Enabled { get; set; } = true;
    public string Variants { get; set; } = "control"; // comma-separated, e.g. "control,variant-a"
    public string Weights { get; set; } = "100"; // comma-separated ints, same length as Variants
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Sticky variant assignment - SubjectKey is the logged-in user's id, or a client-generated
/// anonymous id for a guest (same "client-generated id, server never invents one" pattern as
/// Cart.SessionId). Created once, on a subject's first evaluation of a flag, and never changed
/// after - see FeatureFlagsController.Evaluate.
/// </summary>
public class FeatureFlagAssignment
{
    public long Id { get; set; }
    public Guid FlagId { get; set; }
    public string SubjectKey { get; set; } = default!;
    public string Variant { get; set; } = default!;
    public DateTime AssignedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Exposure/conversion event log for basic experiment analytics (AdminFeatureFlagsController's
/// per-variant stats are just COUNT()s over this table, grouped by Variant and EventType).
/// EXPOSURE is recorded every time Evaluate resolves a variant for a subject; CONVERSION is
/// recorded explicitly by the frontend when the subject completes whatever the experiment is
/// measuring (e.g. placed an order) - see FeatureFlagsController.Convert.
/// </summary>
public class FeatureFlagEvent
{
    public long Id { get; set; }
    public Guid FlagId { get; set; }
    public string SubjectKey { get; set; } = default!;
    public string Variant { get; set; } = default!;
    public string EventType { get; set; } = default!; // EXPOSURE, CONVERSION
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Loyalty points ledger - one row per earn/redeem/adjustment, balance is always the SUM of a
/// user's rows rather than a cached column (same append-only-ledger pattern as
/// InventoryTransaction for stock). Type is EARNED (awarded when an order is paid - see
/// OrdersController.VerifyPayment), REDEEMED (applied as a checkout discount - Points is
/// negative), or ADJUSTED (a manual admin credit/debit from the Users page - Points can be
/// either sign). Points earned/redeemed are NOT reversed if the order is later cancelled or
/// returned - same simplicity trade-off as the rest of this session's work (see Exchange flow's
/// own doc comment), flagged here for anyone adding that later.
/// </summary>
public class LoyaltyTransaction
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public Guid? OrderId { get; set; }
    public string Type { get; set; } = default!;
    public int Points { get; set; }
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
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
    /// <summary>Snapshotted at order-placement time (see OrdersController) - whether this line
    /// was only possible because the variant allowed pre-order. Kept even if the admin later
    /// turns AllowPreorder back off, so the order's own history stays accurate.</summary>
    public bool IsPreorder { get; set; }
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

    /// <summary>RETURN (refund, the original flow) or EXCHANGE (swap for a different size/color
    /// of the same product, no money changes hands). Approval and reverse-pickup scheduling
    /// are identical for both - only the final resolution step differs: IssueRefund for RETURN,
    /// AdminReturnsController.CompleteExchange for EXCHANGE.</summary>
    public string Type { get; set; } = "RETURN";
    /// <summary>The variant the shopper wants instead, chosen at request time from the same
    /// product's other active variants - see ReturnsController.ExchangeOptions. Null for RETURN.</summary>
    public Guid? ExchangeToVariantId { get; set; }
    /// <summary>Size/color labels snapshotted when the exchange was requested, purely for
    /// display before an admin resolves it (the live variant's stock can change in the
    /// meantime) - CompleteExchange re-reads the live variant rather than trusting these.</summary>
    public string? ExchangeToSizeSnapshot { get; set; }
    public string? ExchangeToColorSnapshot { get; set; }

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

/// <summary>
/// A pre-purchase "does this run small?" style question, asked by any logged-in shopper (no
/// purchase required, unlike ProductReview - Q&A exists precisely for people still deciding
/// whether to buy). AnswerText/AnsweredAt/AnsweredByUserId are all null until an admin answers;
/// IsVisible lets a moderator hide a question (spam, off-topic) without deleting it outright.
/// </summary>
/// <summary>
/// A store-wide "buy more, save more" tier - e.g. MinQty=3/DiscountPercent=5 means "3+ items
/// in the cart gets 5% off the whole subtotal". Cart-wide (summed across every item,
/// regardless of product) rather than per-product, so it reads simply as one promotional
/// banner ("Buy 3+, save 5%!") instead of a different deal per product. OrdersController's
/// ComputePricing picks the single highest-MinQty tier the cart's total quantity qualifies
/// for and stacks its discount additively with any coupon/first-order discount.
/// </summary>
public class QuantityDiscountTier
{
    public int Id { get; set; }
    public int MinQty { get; set; }
    public decimal DiscountPercent { get; set; }
    public bool IsActive { get; set; } = true;
}

public class ProductQuestion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid ProductId { get; set; }
    public Guid UserId { get; set; }
    public string QuestionText { get; set; } = default!;
    public string? AnswerText { get; set; }
    public Guid? AnsweredByUserId { get; set; }
    public DateTime? AnsweredAt { get; set; }
    public bool IsVisible { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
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
