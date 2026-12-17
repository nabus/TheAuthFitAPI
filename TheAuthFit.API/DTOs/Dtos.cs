namespace TheAuthFit.API.DTOs;

// ---------- OTP / Auth ----------
public record SendOtpRequest(string Target, string Channel, string Purpose); // Channel: EMAIL|SMS
public record VerifyOtpRequest(string Target, string Purpose, string Code);
/// <summary>Phone is mandatory (E.164, e.g. "+91XXXXXXXXXX"); email is optional; used for both login and signup.</summary>
/// <summary>VerificationToken is the proof returned by /verify-otp - login is refused without it.</summary>
public record CustomerLoginRequest(string Phone, string VerificationToken, string? Email, string? FullName);
/// <summary>Alternative to the OTP flow above, for a shopper who has set a password (see
/// SetPasswordRequest) - just phone + password, no verificationToken involved.</summary>
public record PasswordLoginRequest(string Phone, string Password);
// ---------- Customer profile ----------
public record ProfileDto(Guid Id, string Phone, string? FullName, string? Email, string? Gender, bool HasPassword);
public record UpdateProfileRequest(string FullName, string? Email, string? Gender);
/// <summary>Sets or changes the shopper's optional sign-in password. CurrentPassword is required
/// only when the account already has one (HasPassword on ProfileDto) - the very first time a
/// shopper (who's only ever used OTP) sets a password, there's nothing to confirm against.</summary>
public record SetPasswordRequest(string? CurrentPassword, string NewPassword);

/// <summary>The one place these three independent opt-outs are shown together. Transactional
/// emails (order confirmation/shipped/delivered/refund) are deliberately not listed here -
/// they're never optional.</summary>
public record NotificationPreferencesDto(bool NewsletterSubscribed, bool AbandonedCartEmailOptOut, int StockAlertCount, string? Email);
public record UpdateNotificationPreferencesRequest(bool NewsletterSubscribed, bool AbandonedCartEmailOptOut);

public record AdminLoginRequest(string Username, string Password);
public record AuthResponse(string Token, DateTime ExpiresAt, object User);

// ---------- Countries ----------
public record CountryDto(int Id, string IsoCode, string Name, string DialCode, string? FlagEmoji);

// ---------- Delivery pincode check ----------
/// <summary>Result of the product page's "Check delivery" pincode lookup. City/State come from
/// a separate free postal lookup (India Post), not from Shiprocket - either can be null if that
/// lookup didn't find anything, without affecting Serviceable.</summary>
public record PincodeCheckResultDto(bool Serviceable, string? EstimatedDelivery, bool CodAvailable, string? City, string? District, string? State);

// ---------- Admin: application error/warning logs ----------
// List rows omit StackTrace to keep the page payload small; the detail endpoint includes it.
public record AppLogListItemDto(long Id, DateTime OccurredAt, string Level, string Category, string Message,
    string? ExceptionType, string? RequestMethod, string? RequestPath);
public record AppLogDetailDto(long Id, DateTime OccurredAt, string Level, string Category, string Message,
    string? ExceptionType, string? StackTrace, string? RequestMethod, string? RequestPath);

// ---------- Admin: Users ----------
/// <summary>Computed, not stored - see AdminUsersController.ComputeSegment for the exact rule.
/// NO_ORDERS (never bought), NEW (exactly one order), REPEAT (2+ orders), VIP (5+ orders or
/// Rs. 20,000+ lifetime spend), AT_RISK (has ordered before but nothing in 90+ days - this one
/// takes priority over VIP/REPEAT/NEW, so a lapsed VIP or repeat customer shows as AT_RISK, not
/// VIP/REPEAT, since re-engaging them is the more actionable signal).</summary>
public record AdminUserListItemDto(Guid Id, string Phone, string? Email, string? FullName, bool PhoneVerified,
    bool EmailVerified, DateTime CreatedAt, string Status, string? StatusReason, DateTime? StatusChangedAt,
    string? StatusChangedBy, int OrderCount, decimal TotalSpent, string Segment);
public record AdminUserDetailDto(Guid Id, string Phone, string? Email, string? FullName, string? Gender,
    bool PhoneVerified, bool EmailVerified, DateTime CreatedAt, string Status, string? StatusReason,
    DateTime? StatusChangedAt, string? StatusChangedBy, int OrderCount, decimal TotalSpent, string? ReferralCode,
    string Segment);
public record SetUserStatusRequest(string Status, string? Reason); // Status: ACTIVE|DEACTIVATED|BLACKLISTED

/// <summary>One row per segment, for the summary strip above the admin Users list/filter.</summary>
public record CustomerSegmentCountDto(string Segment, int Count);

// ---------- Admin: top-bar notification icons ----------
public record AdminNotificationSummaryDto(int NewErrorCount, int LowStockCount, int PendingReturnsCount,
    int PendingRefundsCount, int PayoutsReadyCount);

// ---------- Products ----------
/// <summary>AverageRating/ReviewCount are null/0 when the product has no visible reviews yet -
/// the frontend card hides the rating pill in that case rather than showing "0 | 0".
/// IsBestseller marks the catalogue-wide top sellers by units sold in paid orders (see
/// ProductsController.GetBestsellerProductIds) - not a per-category or per-page ranking.</summary>
/// PrimaryColorLookupId is whichever color the PrimaryImageUrl itself is tagged with (same
/// image, same row - see ProductsController's matched OrderBy/FirstOrDefault pair), so the
/// product detail page can be told to open on that same color instead of defaulting to
/// whichever color happens to be first among the product's variants.
/// TotalStockQty is the sum of StockQty across every active variant - used only to drive the
/// "Only N left" urgency badge on the card (frontend applies its own low-stock threshold), not
/// shown as a precise number anywhere a shopper could mistake it for a single variant's stock.
public record ProductListItemDto(Guid Id, string Name, string Slug, string? PrimaryImageUrl,
    int? PrimaryColorLookupId, decimal Price, decimal? DiscountPrice, string? BrandName,
    bool InStock, bool IsUnisex, double? AverageRating, int ReviewCount, bool IsBestseller,
    int TotalStockQty);

/// <summary>A single gallery photo with its three purpose-cropped variants, optionally tagged to one color.</summary>
public record ProductImageDto(string DetailUrl, string CardUrl, string ThumbUrl, int? ColorLookupId);

/// <summary>Same shape as ProductListItemDto plus SoleVariantId: set only when the paired
/// product has exactly one active variant (e.g. a one-size accessory), letting the "Frequently
/// bought together" strip offer a one-click add instead of sending the shopper to pick a size.</summary>
public record ProductPairingItemDto(Guid Id, string Name, string Slug, string? PrimaryImageUrl,
    int? PrimaryColorLookupId, decimal Price, decimal? DiscountPrice, string? BrandName,
    bool InStock, bool IsUnisex, double? AverageRating, int ReviewCount, bool IsBestseller,
    int TotalStockQty, Guid? SoleVariantId);

/// <summary>"Runs small/large" hint derived from WRONG_SIZE exchange data - see
/// ProductsController.SizeFitHint for how it's computed. Hint is null (and should not be shown)
/// until there's both enough WRONG_SIZE exchange history for this product and a clear majority
/// direction in it - SampleSize is how many usable (size-comparable) exchanges that's based on.</summary>
public record SizeFitHintDto(string? Hint, int SampleSize);

public record ProductVariantDto(Guid Id, string? Size, int? ColorLookupId, string? Color, string? ColorHex,
    decimal Price, int StockQty, bool IsActive, bool AllowPreorder, string? PreorderEta);

public record ProductDetailDto(Guid Id, string Sku, string Name, string Slug, string? Description,
    string? BrandName, List<string> CategoryNames, bool IsUnisex, decimal BasePrice, decimal? DiscountPrice,
    List<ProductImageDto> Images, List<ProductVariantDto> Variants, string? FabricDetails);

public record UpsertProductRequest(
    string Sku, string Name, string Slug, string? Description,
    int? BrandId, List<int> CategoryIds, decimal BasePrice, decimal? DiscountPrice, decimal GstPercent,
    List<UpsertImageRequest> Images, List<UpsertVariantRequest> Variants, string? FabricDetails = null);

/// <summary>All three URLs come straight from one upload response - see AdminUploadsController.</summary>
public record UpsertImageRequest(string DetailUrl, string CardUrl, string ThumbUrl, int? ColorLookupId);

public record UpsertVariantRequest(Guid? Id, int? SizeLookupId, int? ColorLookupId,
    string VariantSku, decimal? PriceOverride, int StockQty, int ReorderLevel,
    bool AllowPreorder = false, string? PreorderEta = null);

// ---------- Inventory ----------
public record InventoryAdjustmentRequest(Guid VariantId, int ChangeQty, string Reason, string? ReferenceId);

// ---------- Coupons ----------
public record UpsertCouponRequest(string Code, string? Description, string DiscountType, decimal DiscountValue,
    decimal? MaxDiscountAmount, decimal MinOrderAmount, int? UsageLimitTotal, int UsageLimitPerUser,
    DateTime ValidFrom, DateTime ValidTo, bool IsActive);

public record ApplyCouponRequest(string Code, decimal CartSubtotal);
public record ApplyCouponResponse(bool Valid, string? Message, decimal DiscountAmount);

// ---------- Cart ----------
public record AddCartItemRequest(Guid VariantId, int Quantity);
public record CartItemDto(Guid CartItemId, Guid VariantId, string ProductSlug, string ProductName,
    string? Size, string? Color, int? ColorLookupId,
    string? ImageUrl, decimal UnitPrice, int Quantity, int AvailableStock);
public record CartSummaryDto(Guid CartId, List<CartItemDto> Items, decimal Subtotal);

// ---------- Checkout / Orders ----------
public record AddressRequest(string? Label, string Line1, string? Line2, string? Landmark, string City, string State,
    string Pincode, string Country);

public record UserAddressDto(Guid Id, string? Label, string Line1, string? Line2, string? Landmark, string City, string State,
    string Pincode, string Country, bool IsDefault);

public record CheckoutRequest(Guid AddressId, string? CouponCode, string PaymentMethod, string? ReferralCode = null,
    int PointsToRedeem = 0, string? GiftCardCode = null); // PaymentMethod: UPI|CARD|NETBANKING|WALLET

public record CreateOrderResponse(Guid OrderId, string OrderNumber, decimal TotalAmount,
    string RazorpayOrderId, string RazorpayKeyId);

public record VerifyPaymentRequest(Guid OrderId, string RazorpayOrderId, string RazorpayPaymentId, string RazorpaySignature, string? SessionId = null);

public record OrderSummaryDto(Guid Id, string OrderNumber, decimal TotalAmount, string Status,
    string PaymentStatus, DateTime PlacedAt);

/// <summary>Generic page wrapper for list endpoints with server-side paging (order history,
/// referred orders). TotalCount is the count across every row matching the current filters,
/// not just what's in Items, so the frontend can work out how many pages exist.</summary>
public record PagedResultDto<T>(List<T> Items, int TotalCount, int Page, int PageSize);

public record OrderItemDto(string Name, string? Size, string? Color, decimal UnitPrice, int Quantity,
    decimal LineTotal, string? Slug, string? ImageUrl, bool IsPreorder);
public record OrderAddressDto(string Line1, string? Line2, string? Landmark, string City, string State, string Pincode);
public record OrderHistoryDto(string Status, string? Note, DateTime CreatedAt);
public record OrderDetailDto(Guid Id, string OrderNumber, string Status, string PaymentStatus, DateTime PlacedAt,
    decimal Subtotal, decimal DiscountAmount, decimal ShippingFee, decimal TaxAmount, decimal TotalAmount,
    string? CourierName, string? TrackingNumber, string? TrackingUrl, DateTime? ShippedAt, DateTime? DeliveredAt,
    OrderAddressDto? Address, List<OrderItemDto> Items, List<OrderHistoryDto> History,
    string? RefundId, decimal? RefundedAmount, DateTime? RefundedAt);

public record UpdateOrderStatusRequest(string Status, string? Note, string? CourierName, string? TrackingNumber, string? TrackingUrl);

public record ReorderRequest(string SessionId);
/// <summary>One line that didn't make it into the cart unchanged - either skipped entirely
/// (Message explains why: no longer available, out of stock) or added at a reduced quantity
/// (Message says how many of how many were actually added).</summary>
public record ReorderNoteDto(string ProductName, string Message);
public record ReorderResultDto(int AddedCount, List<ReorderNoteDto> Notes);

/// <summary>Bulk status change for the admin Orders grid's row-checkbox selection - see
/// AdminOrdersController.BulkUpdateStatus. Deliberately simpler than the single-order
/// UpdateStatus: no courier/tracking fields (those are per-order) and no Shiprocket call, since
/// a bulk "mark as Packed" has no per-order address/courier decision to make automatically.</summary>
public record BulkOrderStatusRequest(List<Guid> OrderIds, string Status, string? Note);

/// <summary>Customer self-cancel, only allowed while an order is PAID or PACKED (see
/// OrdersController.CancelOrder). Reason is optional and just recorded in order history.</summary>
public record CancelOrderRequest(string? Reason);

// ---------- Reviews ----------
public record ReviewImageDto(string Url, string ThumbUrl);
public record ReviewDto(Guid Id, int Rating, string? Comment, DateTime CreatedAt, string ReviewerName, List<ReviewImageDto> Images);
public record ReviewSummaryDto(double Average, int Count, int[] Distribution); // Distribution[0] = 1-star ... [4] = 5-star
public record ReviewListDto(ReviewSummaryDto Summary, List<ReviewDto> Items);
public record MyReviewStateDto(bool CanReview, ReviewDto? Review);
public record UpsertReviewRequest(int Rating, string? Comment, List<ReviewImageDto>? Images);
public record AdminReviewDto(Guid Id, string ProductName, string ProductSlug, string ReviewerName, string? ReviewerPhone,
    int Rating, string? Comment, bool IsVisible, DateTime CreatedAt, List<ReviewImageDto> Images);

// ---------- Lookup / master data ----------
public record LookupValueDto(int Id, string Code, string Label, int SortOrder, bool IsActive, string? SwatchHex);
public record UpsertLookupValueRequest(string TypeCode, string Code, string Label, int SortOrder, string? SwatchHex);

/// <summary>One brand actually represented among the products in the current category/search
/// context - see ProductFilterOptionsDto.Brands below.</summary>
public record BrandOptionDto(int Id, string Name);

/// <summary>
/// For the shop page's price slider + color/size/brand checkboxes. MinPrice/MaxPrice are the
/// effective (post-discount) price bounds, and Colors/Sizes/Brands each list only the values
/// actually worn by an active variant (or, for Brands, an active product) in this category/
/// search context - never the full lookup table, so a shopper never sees a checkbox for a
/// color/size/brand nothing in view actually comes in. Sizes are ordered by the admin-configured
/// SortOrder (XS/S/M/L/... rather than alphabetical); Brands are ordered by name.
/// </summary>
public record ProductFilterOptionsDto(decimal MinPrice, decimal MaxPrice, List<LookupValueDto> Colors,
    List<LookupValueDto> Sizes, List<BrandOptionDto> Brands);

/// <summary>
/// One typeahead row below the search box: a category, brand, or color whose name matches what's
/// been typed, plus how many active products it would turn up if clicked. Count is the size of
/// that whole category/brand/color (not re-filtered by the typed text), since clicking the
/// suggestion is meant to browse it, not re-run the same text search.
/// </summary>
public record SearchMatchDto(string Label, string Type, int Count, string? CategorySlug, int? ColorId, string? SwatchHex);

/// <summary>Minimal product shape for the typeahead's preview thumbnails - just enough to show
/// an image, name and price, not the full ProductListItemDto (no rating/bestseller lookups for
/// a dropdown that fires on every keystroke).</summary>
public record SearchPreviewProductDto(string Name, string Slug, string? PrimaryImageUrl, decimal Price, decimal? DiscountPrice);

public record SearchSuggestionsDto(string Query, int TotalCount, List<SearchMatchDto> Matches, List<SearchPreviewProductDto> Products);

// ---------- Admin: full product detail for the edit form ----------
public record AdminProductImageDto(int Id, string DetailUrl, string CardUrl, string ThumbUrl, int? ColorLookupId);
public record AdminProductVariantDto(Guid Id, int? SizeLookupId, int? ColorLookupId, string VariantSku,
    decimal? PriceOverride, int StockQty, int ReorderLevel, bool AllowPreorder, string? PreorderEta);
public record AdminProductDetailDto(Guid Id, string Sku, string Name, string Slug, string? Description,
    int? BrandId, List<int> CategoryIds, decimal BasePrice, decimal? DiscountPrice, decimal GstPercent,
    List<AdminProductImageDto> Images, List<AdminProductVariantDto> Variants, string? FabricDetails);

/// <summary>"Frequently bought together" pairing, as shown on the admin edit form's picker -
/// one admin-chosen product (up to 3 per product), with just enough shown to identify it.</summary>
public record AdminProductPairingDto(Guid ProductId, string Name, string Sku, string? ThumbUrl, bool IsActive);
/// <summary>Replaces the full set of pairings for this product - not a patch/append, since the
/// admin edit form always submits its complete current picker selection. Capped at 3 server-side.</summary>
public record UpdateProductPairingsRequest(List<Guid> PairedProductIds);

// ---------- Returns ----------
/// <summary>One order line the shopper could file a return against, with whether they already have.
/// ProductId/VariantId let the frontend fetch exchange options (other variants of this product)
/// without a second round trip to the product-detail page.</summary>
public record ReturnableOrderItemDto(Guid OrderItemId, Guid OrderId, string OrderNumber, string ProductName,
    string? Size, string? Color, decimal LineTotal, DateTime PlacedAt, bool AlreadyRequested,
    Guid ProductId, Guid VariantId);

/// <summary>Another active variant of the same product the shopper could exchange into - see
/// ReturnsController.ExchangeOptions.</summary>
public record ExchangeVariantOptionDto(Guid VariantId, string? Size, string? Color, int StockQty, bool AllowPreorder);

/// <summary>Type is "RETURN" (default, refund) or "EXCHANGE" (swap for a different size/color -
/// ExchangeToVariantId is then required and must be another active variant of the same product).</summary>
public record CreateReturnRequest(Guid OrderId, Guid OrderItemId, string Reason, string? Description,
    string Type = "RETURN", Guid? ExchangeToVariantId = null);

public record ReturnRequestDto(Guid Id, string OrderNumber, string ProductName, string? Size, string? Color,
    string Reason, string? Description, string Status, DateTime CreatedAt, List<string> PhotoUrls,
    string PickupStatus, string? PickupAwbCode, string? PickupCourierName, DateTime? PickupScheduledAt,
    string Type, string? ExchangeToSize, string? ExchangeToColor);

/// <summary>Admin view - includes who filed it, since the admin queue isn't scoped to one customer.
/// ItemAmount is the returned item's own line total (UnitPrice * Quantity), shown as the
/// suggested/default refund amount - admin can still override it in IssueRefundRequest.
/// PickupStatus/PickupError mirror the Shiprocket reverse-pickup flow triggered on approval -
/// see AdminReturnsController.UpdateStatus and SchedulePickup. Type/ExchangeTo* mirror
/// ReturnRequestDto - see AdminReturnsController.CompleteExchange for how an EXCHANGE resolves.</summary>
public record AdminReturnRequestDto(Guid Id, string OrderNumber, string CustomerName, string CustomerPhone,
    string ProductName, string? Size, string? Color, string Reason, string? Description,
    string Status, string? AdminNotes, DateTime CreatedAt, decimal ItemAmount,
    string? RefundId, decimal? RefundedAmount, DateTime? RefundedAt, List<string> PhotoUrls,
    string PickupStatus, string? PickupAwbCode, string? PickupCourierName, DateTime? PickupScheduledAt, string? PickupError,
    string Type, string? ExchangeToSize, string? ExchangeToColor, Guid? ExchangeToVariantId);

public record UpdateReturnStatusRequest(string Status, string? AdminNotes);

/// <summary>Amount is optional - defaults to the returned item's own line total
/// (ItemAmount above) when omitted, and is rejected if it exceeds that amount.</summary>
public record IssueRefundRequest(decimal? Amount);

// ---------- Refer & Earn ----------
public record ReferralBankDetailDto(string AccountHolderName, string AccountNumberMasked, string Ifsc);
public record SaveBankDetailRequest(string AccountHolderName, string AccountNumber, string Ifsc);

/// <summary>One row in the referrer's own earnings list. DisplayStatus is one of:
/// AWAITING_DELIVERY, GRACE_PERIOD, ELIGIBLE, PAID, CANCELLED.</summary>
public record ReferralOrderDto(Guid Id, string OrderNumber, DateTime PlacedAt, string OrderDeliveryStatus,
    decimal OrderValue, decimal CommissionRate, decimal CommissionAmount, string DisplayStatus,
    DateTime? EligibleAt, DateTime? PaidAt);

/// <summary>TotalEarned/PendingAmount are lifetime totals across every referred order ever -
/// unaffected by the date/order-ID filters a shopper applies to the Orders list below, which
/// only narrow and paginate that list (OrdersTotalCount is its filtered row count).</summary>
public record ReferralSummaryDto(string Code, string ShareUrl, ReferralBankDetailDto? BankDetail,
    decimal TotalEarned, decimal PendingAmount, List<ReferralOrderDto> Orders, int OrdersTotalCount);

// ---------- Admin: referrals ----------
public record AdminReferralOrderDto(Guid Id, string OrderNumber, string ReferrerName, string ReferrerPhone,
    string Code, string BuyerName, string BuyerPhone, decimal OrderValue, decimal CommissionRate,
    decimal CommissionAmount, string OrderDeliveryStatus, DateTime? DeliveredAt, DateTime? EligibleAt,
    string DisplayStatus, bool NeedsClawback, DateTime? PaidAt, string? PayoutReference, DateTime CreatedAt);

public record MarkReferralPaidRequest(string PayoutReference);
public record AdminReferralBankDetailDto(string AccountHolderName, string AccountNumber, string Ifsc);

// ---------- Wishlist ----------
public record WishlistItemDto(Guid ProductId, string Name, string Slug, string? PrimaryImageUrl,
    decimal Price, decimal? DiscountPrice, bool InStock, DateTime CreatedAt);
public record AddWishlistRequest(Guid ProductId);
/// <summary>Token is an opaque, encrypted blob (ASP.NET Core Data Protection) that decrypts
/// back to the owner's user id server-side - nothing meaningful can be read from it, and it
/// never expires unless the server's data-protection keys are rotated/cleared.</summary>
public record WishlistShareLinkDto(string Token, string Url);

// ---------- Product Q&A ----------
public record ProductQuestionDto(Guid Id, string QuestionText, string? AnswerText, string AskedByName,
    DateTime CreatedAt, DateTime? AnsweredAt);
public record AskQuestionRequest(string QuestionText);
public record AnswerQuestionRequest(string AnswerText);
public record AdminProductQuestionDto(Guid Id, string ProductName, string ProductSlug, string AskedByName,
    string Phone, string QuestionText, string? AnswerText, bool IsVisible, DateTime CreatedAt, DateTime? AnsweredAt);

// ---------- Quantity discount tiers ("buy more, save more") ----------
public record QuantityDiscountTierDto(int Id, int MinQty, decimal DiscountPercent, bool IsActive);
public record UpsertQuantityDiscountTierRequest(int MinQty, decimal DiscountPercent, bool IsActive);

// ---------- Back-in-stock alerts ----------
public record SubscribeStockAlertRequest(Guid VariantId);
public record SubscribeVariantAvailabilityRequest(Guid ProductId, string Size, int? ColorLookupId);

// ---------- Admin dashboard analytics ----------
public record DailySalesPointDto(DateTime Date, decimal Revenue, int Orders);
public record TopProductDto(string ProductName, int UnitsSold, decimal Revenue);
public record OrderStatusCountDto(string Status, int Count);
/// <summary>"Guest" here means an order that's the buyer's first-ever order and whose account
/// never went on to set a password - see AdminDashboardController.BuildSummary for the exact
/// rule (there's no literal anonymous checkout in this app, every order needs an OTP-verified
/// account).</summary>
public record GuestVsSignedInDto(int GuestOrders, decimal GuestRevenue, decimal GuestAvgOrderValue,
    int SignedInOrders, decimal SignedInRevenue, decimal SignedInAvgOrderValue);
public record DashboardSummaryDto(int Days, decimal TotalRevenue, int OrderCount, decimal AvgOrderValue,
    List<DailySalesPointDto> Daily, List<TopProductDto> TopProducts, List<OrderStatusCountDto> StatusBreakdown,
    GuestVsSignedInDto CheckoutMix);

// ---------- Storefront AI chat widget ----------
/// <summary>Role is "user" or "assistant" - anything else is coerced to "user" by ChatController.</summary>
public record ChatTurnDto(string Role, string Content);
public record ChatRequestDto(List<ChatTurnDto> Messages);
public record ChatResponseDto(string Reply);

// ---------- Contact us ----------
/// <summary>Website is a honeypot field - left blank and visually hidden on the real form, so a
/// filled value means a bot filled every input blindly. See ContactController.Submit.</summary>
public record ContactRequestDto(string Name, string Email, string? Phone, string? Subject, string Message, string? Website = null);

// ---------- Loyalty points ----------
/// <summary>PointValue is what one point is worth as a checkout discount (Rupees); MinRedeem is
/// the smallest redemption OrdersController.ComputePricing will accept (a smaller request is
/// silently ignored, not rejected); EarnDivisor is "1 point per Rs. X of subtotal" - see
/// OrdersController.VerifyPayment for where points are actually awarded.</summary>
/// <summary>Tier is BRONZE/SILVER/GOLD, computed from lifetime spend - see LoyaltyTierService.
/// NextTierSpend is how much more the shopper needs to spend to reach the next tier up (null at
/// GOLD, the top tier). PointsMultiplier is the current tier's earn multiplier, AlwaysFreeShipping
/// whether it overrides the usual cart-value shipping threshold.</summary>
public record LoyaltyBalanceDto(int Balance, decimal PointValue, int MinRedeem, decimal EarnDivisor,
    string Tier, decimal LifetimeSpend, decimal? NextTierSpend, decimal PointsMultiplier, bool AlwaysFreeShipping);
public record LoyaltyTransactionDto(long Id, string Type, int Points, string? Description, DateTime CreatedAt, string? OrderNumber);
public record AdminLoyaltyAdjustRequest(int Points, string Reason); // Points: positive to credit, negative to debit

// ---------- Gift cards / store credit ----------
public record GiftCardPurchaseRequest(decimal Amount, string RecipientEmail, string? RecipientName, string? SenderName, string? Message);
public record GiftCardPurchaseResponse(Guid GiftCardId, decimal Amount, string RazorpayOrderId, string RazorpayKeyId);
public record VerifyGiftCardPaymentRequest(Guid GiftCardId, string RazorpayOrderId, string RazorpayPaymentId, string RazorpaySignature);
/// <summary>Public, code-only lookup - used both on the storefront "check your balance" box
/// and as the checkout page's live-apply preview, so it deliberately carries nothing about who
/// purchased or received the card.</summary>
public record GiftCardBalanceDto(bool Found, string? Code, decimal Balance, string? Status, DateTime? ExpiresAt);
public record GiftCardTransactionDto(long Id, string Type, decimal Amount, string? Description, DateTime CreatedAt, string? OrderNumber);
/// <summary>A customer's own "my gift cards" list - only cards THEY purchased (GiftCard.
/// PurchasedByUserId == current user), not cards gifted to them, since redeeming is still by
/// code at checkout regardless of who holds it. Balance is the live SUM(), same as every other
/// gift card read.</summary>
public record MyGiftCardListItemDto(Guid Id, string Code, decimal InitialValue, decimal Balance, string Status,
    string? RecipientEmail, string? RecipientName, string? Message, DateTime? ExpiresAt, DateTime CreatedAt);
public record AdminGiftCardListItemDto(Guid Id, string Code, decimal InitialValue, decimal Balance, string Status,
    string? RecipientEmail, string? RecipientName, string? PurchasedByPhone, DateTime? ExpiresAt, DateTime CreatedAt);
public record AdminIssueGiftCardRequest(decimal Amount, string RecipientEmail, string? RecipientName, string Reason, DateTime? ExpiresAt = null);
public record AdminGiftCardAdjustRequest(decimal Amount, string Reason); // Amount: positive to credit, negative to debit
public record AdminSetGiftCardStatusRequest(string Status); // ACTIVE or DISABLED

// ---------- Newsletter / marketing campaigns ----------
public record NewsletterSubscribeRequest(string Email);
public record AdminNewsletterSubscriberDto(Guid Id, string Email, string Status, DateTime SubscribedAt, DateTime? UnsubscribedAt);
public record AdminCampaignListItemDto(Guid Id, string Subject, string Audience, string Status, int RecipientCount, int FailedCount, DateTime CreatedAt, DateTime? SentAt);
public record AdminCampaignDetailDto(Guid Id, string Subject, string Body, string Audience, string Status, int RecipientCount, int FailedCount, DateTime CreatedAt, DateTime? SentAt);
public record AdminCreateCampaignRequest(string Subject, string Body, string Audience); // Audience: SUBSCRIBERS | ALL_CUSTOMERS

// ---------- Blog / lookbook CMS ----------
public record BlogPostListItemDto(Guid Id, string Title, string Slug, string? Excerpt, string? CoverImageUrl, string Category, string? AuthorName, DateTime? PublishedAt);
public record BlogPostDetailDto(Guid Id, string Title, string Slug, string? Excerpt, string Body, string? CoverImageUrl, string Category, string? AuthorName, string? Tags, DateTime? PublishedAt);
public record AdminBlogPostListItemDto(Guid Id, string Title, string Slug, string Category, string Status, DateTime CreatedAt, DateTime UpdatedAt, DateTime? PublishedAt);
public record AdminBlogPostDetailDto(Guid Id, string Title, string Slug, string? Excerpt, string Body, string? CoverImageUrl, string Category, string Status, string? AuthorName, string? Tags, DateTime CreatedAt, DateTime UpdatedAt, DateTime? PublishedAt);
public record AdminSaveBlogPostRequest(string Title, string? Slug, string? Excerpt, string Body, string? CoverImageUrl, string Category, string? AuthorName, string? Tags);

// ---------- Feature flags / A/B testing ----------
/// <summary>Result of evaluating a flag for a subject - Variant is always populated (falls back
/// to the first configured variant when the flag is disabled, i.e. the kill-switch state), so
/// the frontend never has to special-case "no assignment yet".</summary>
public record FeatureFlagEvaluationDto(string Key, string Variant, bool Enabled);
public record FeatureFlagConvertRequest(string Key, string? AnonymousId = null);
public record AdminFeatureFlagListItemDto(Guid Id, string Key, string? Description, bool Enabled, string Variants, string Weights, DateTime CreatedAt, DateTime UpdatedAt);
public record AdminSaveFeatureFlagRequest(string Key, string? Description, bool Enabled, string Variants, string Weights);
public record FeatureFlagVariantStatDto(string Variant, int Assignments, int Exposures, int Conversions, double ConversionRate);
public record AdminFeatureFlagStatsDto(Guid Id, string Key, List<FeatureFlagVariantStatDto> Variants);

// ---------- Admin Shipments (Shiprocket order/shipment status) ----------
/// <summary>One row of the admin Shipments list - the forward-shipment counterpart to
/// AdminReturnRequestDto's reverse-pickup fields. ShiprocketStatus is Shiprocket's own raw
/// status text (verbatim, e.g. "OUT FOR DELIVERY"); Status is our own coarse pipeline value
/// (PACKED/SHIPPED/DELIVERED/...) - shown side by side since they don't always say the same
/// thing (e.g. Status can still read PACKED while ShiprocketStatus already says "IN TRANSIT",
/// if that particular raw status doesn't map onto our coarse pipeline).</summary>
public record AdminShipmentDto(Guid Id, string OrderNumber, string CustomerName, string CustomerPhone,
    string Status, string? ShiprocketStatus, DateTime? ShiprocketStatusUpdatedAt,
    string? ShiprocketOrderId, string? ShiprocketShipmentId, string? CourierName,
    string? TrackingNumber, string? TrackingUrl, DateTime PlacedAt, DateTime? ShippedAt, DateTime? DeliveredAt);

public record AdminShipmentStatusHistoryEntryDto(string Status, string? Note, DateTime CreatedAt);

/// <summary>Full detail behind one shipment row, including its status-history timeline -
/// already recorded in OrderStatusHistory for every coarse-status transition (admin-driven,
/// webhook-driven, or from a manual refresh), just not previously surfaced anywhere.</summary>
public record AdminShipmentDetailDto(Guid Id, string OrderNumber, string Status, string? ShiprocketStatus,
    DateTime? ShiprocketStatusUpdatedAt, string? ShiprocketOrderId, string? ShiprocketShipmentId,
    string? CourierName, string? TrackingNumber, string? TrackingUrl,
    List<AdminShipmentStatusHistoryEntryDto> History);

/// <summary>One scan-event entry from Shiprocket's own live tracking response - distinct from
/// AdminShipmentStatusHistoryEntryDto above, which is our own saved history (only one entry per
/// coarse-status change); this is Shiprocket's full raw activity log, fetched live and not
/// persisted, shown only in the "Refresh" result itself.</summary>
public record AdminShipmentTrackingActivityDto(string? Date, string? Status, string? Location);
public record AdminShipmentRefreshResultDto(string? ShiprocketStatus, string Status,
    List<AdminShipmentTrackingActivityDto> Activities);
