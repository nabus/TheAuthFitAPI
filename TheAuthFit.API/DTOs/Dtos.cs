namespace TheAuthFit.API.DTOs;

// ---------- OTP / Auth ----------
public record SendOtpRequest(string Target, string Channel, string Purpose); // Channel: EMAIL|SMS
public record VerifyOtpRequest(string Target, string Purpose, string Code);
/// <summary>Phone is mandatory (E.164, e.g. "+91XXXXXXXXXX"); email is optional; used for both login and signup.</summary>
/// <summary>VerificationToken is the proof returned by /verify-otp - login is refused without it.</summary>
public record CustomerLoginRequest(string Phone, string VerificationToken, string? Email, string? FullName);
// ---------- Customer profile ----------
public record ProfileDto(Guid Id, string Phone, string? FullName, string? Email, string? Gender);
public record UpdateProfileRequest(string FullName, string? Email, string? Gender);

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
public record AdminUserListItemDto(Guid Id, string Phone, string? Email, string? FullName, bool PhoneVerified,
    bool EmailVerified, DateTime CreatedAt, string Status, string? StatusReason, DateTime? StatusChangedAt,
    string? StatusChangedBy, int OrderCount, decimal TotalSpent);
public record AdminUserDetailDto(Guid Id, string Phone, string? Email, string? FullName, string? Gender,
    bool PhoneVerified, bool EmailVerified, DateTime CreatedAt, string Status, string? StatusReason,
    DateTime? StatusChangedAt, string? StatusChangedBy, int OrderCount, decimal TotalSpent, string? ReferralCode);
public record SetUserStatusRequest(string Status, string? Reason); // Status: ACTIVE|DEACTIVATED|BLACKLISTED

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
public record ProductListItemDto(Guid Id, string Name, string Slug, string? PrimaryImageUrl,
    int? PrimaryColorLookupId, decimal Price, decimal? DiscountPrice, string? BrandName,
    bool InStock, bool IsUnisex, double? AverageRating, int ReviewCount, bool IsBestseller);

/// <summary>A single gallery photo with its three purpose-cropped variants, optionally tagged to one color.</summary>
public record ProductImageDto(string DetailUrl, string CardUrl, string ThumbUrl, int? ColorLookupId);

public record ProductVariantDto(Guid Id, string? Size, int? ColorLookupId, string? Color, string? ColorHex,
    decimal Price, int StockQty, bool IsActive);

public record ProductDetailDto(Guid Id, string Sku, string Name, string Slug, string? Description,
    string? BrandName, List<string> CategoryNames, bool IsUnisex, decimal BasePrice, decimal? DiscountPrice,
    List<ProductImageDto> Images, List<ProductVariantDto> Variants);

public record UpsertProductRequest(
    string Sku, string Name, string Slug, string? Description,
    int? BrandId, List<int> CategoryIds, decimal BasePrice, decimal? DiscountPrice, decimal GstPercent,
    List<UpsertImageRequest> Images, List<UpsertVariantRequest> Variants);

/// <summary>All three URLs come straight from one upload response - see AdminUploadsController.</summary>
public record UpsertImageRequest(string DetailUrl, string CardUrl, string ThumbUrl, int? ColorLookupId);

public record UpsertVariantRequest(Guid? Id, int? SizeLookupId, int? ColorLookupId,
    string VariantSku, decimal? PriceOverride, int StockQty, int ReorderLevel);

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

public record CheckoutRequest(Guid AddressId, string? CouponCode, string PaymentMethod, string? ReferralCode = null); // PaymentMethod: UPI|CARD|NETBANKING|WALLET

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
    decimal LineTotal, string? Slug, string? ImageUrl);
public record OrderAddressDto(string Line1, string? Line2, string? Landmark, string City, string State, string Pincode);
public record OrderHistoryDto(string Status, string? Note, DateTime CreatedAt);
public record OrderDetailDto(Guid Id, string OrderNumber, string Status, string PaymentStatus, DateTime PlacedAt,
    decimal Subtotal, decimal DiscountAmount, decimal ShippingFee, decimal TaxAmount, decimal TotalAmount,
    string? CourierName, string? TrackingNumber, string? TrackingUrl, DateTime? ShippedAt, DateTime? DeliveredAt,
    OrderAddressDto? Address, List<OrderItemDto> Items, List<OrderHistoryDto> History,
    string? RefundId, decimal? RefundedAmount, DateTime? RefundedAt);

public record UpdateOrderStatusRequest(string Status, string? Note, string? CourierName, string? TrackingNumber, string? TrackingUrl);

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

/// <summary>
/// For the shop page's price slider + color/size checkboxes. MinPrice/MaxPrice are the effective
/// (post-discount) price bounds, and Colors/Sizes each list only the values actually worn by an
/// active variant of a product in this category/search context - never the full lookup table,
/// so a shopper never sees a checkbox for a color/size nothing in view actually comes in. Sizes
/// are ordered by the admin-configured SortOrder (XS/S/M/L/... rather than alphabetical).
/// </summary>
public record ProductFilterOptionsDto(decimal MinPrice, decimal MaxPrice, List<LookupValueDto> Colors, List<LookupValueDto> Sizes);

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
    decimal? PriceOverride, int StockQty, int ReorderLevel);
public record AdminProductDetailDto(Guid Id, string Sku, string Name, string Slug, string? Description,
    int? BrandId, List<int> CategoryIds, decimal BasePrice, decimal? DiscountPrice, decimal GstPercent,
    List<AdminProductImageDto> Images, List<AdminProductVariantDto> Variants);

// ---------- Returns ----------
/// <summary>One order line the shopper could file a return against, with whether they already have.</summary>
public record ReturnableOrderItemDto(Guid OrderItemId, Guid OrderId, string OrderNumber, string ProductName,
    string? Size, string? Color, decimal LineTotal, DateTime PlacedAt, bool AlreadyRequested);

public record CreateReturnRequest(Guid OrderId, Guid OrderItemId, string Reason, string? Description);

public record ReturnRequestDto(Guid Id, string OrderNumber, string ProductName, string? Size, string? Color,
    string Reason, string? Description, string Status, DateTime CreatedAt, List<string> PhotoUrls,
    string PickupStatus, string? PickupAwbCode, string? PickupCourierName, DateTime? PickupScheduledAt);

/// <summary>Admin view - includes who filed it, since the admin queue isn't scoped to one customer.
/// ItemAmount is the returned item's own line total (UnitPrice * Quantity), shown as the
/// suggested/default refund amount - admin can still override it in IssueRefundRequest.
/// PickupStatus/PickupError mirror the Shiprocket reverse-pickup flow triggered on approval -
/// see AdminReturnsController.UpdateStatus and SchedulePickup.</summary>
public record AdminReturnRequestDto(Guid Id, string OrderNumber, string CustomerName, string CustomerPhone,
    string ProductName, string? Size, string? Color, string Reason, string? Description,
    string Status, string? AdminNotes, DateTime CreatedAt, decimal ItemAmount,
    string? RefundId, decimal? RefundedAmount, DateTime? RefundedAt, List<string> PhotoUrls,
    string PickupStatus, string? PickupAwbCode, string? PickupCourierName, DateTime? PickupScheduledAt, string? PickupError);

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

// ---------- Back-in-stock alerts ----------
public record SubscribeStockAlertRequest(Guid VariantId);
public record SubscribeVariantAvailabilityRequest(Guid ProductId, string Size, int? ColorLookupId);

// ---------- Admin dashboard analytics ----------
public record DailySalesPointDto(DateTime Date, decimal Revenue, int Orders);
public record TopProductDto(string ProductName, int UnitsSold, decimal Revenue);
public record OrderStatusCountDto(string Status, int Count);
public record DashboardSummaryDto(int Days, decimal TotalRevenue, int OrderCount, decimal AvgOrderValue,
    List<DailySalesPointDto> Daily, List<TopProductDto> TopProducts, List<OrderStatusCountDto> StatusBreakdown);

// ---------- Storefront AI chat widget ----------
/// <summary>Role is "user" or "assistant" - anything else is coerced to "user" by ChatController.</summary>
public record ChatTurnDto(string Role, string Content);
public record ChatRequestDto(List<ChatTurnDto> Messages);
public record ChatResponseDto(string Reply);

// ---------- Contact us ----------
/// <summary>Website is a honeypot field - left blank and visually hidden on the real form, so a
/// filled value means a bot filled every input blindly. See ContactController.Submit.</summary>
public record ContactRequestDto(string Name, string Email, string? Phone, string? Subject, string Message, string? Website = null);
