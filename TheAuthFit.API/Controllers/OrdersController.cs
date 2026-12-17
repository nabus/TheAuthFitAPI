using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Checkout requires a customer-scoped JWT (the Angular route guard sends the shopper to
/// OTP login first if they're not authenticated, then returns them here). Creates the order
/// in PENDING_PAYMENT, opens a Razorpay order, and the frontend launches Razorpay Checkout
/// with the returned razorpayOrderId + keyId.
/// </summary>
[ApiController]
[Route("api/orders")]
[Authorize(Policy = "CustomerOnly")]
public class OrdersController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IPaymentService _payments;
    private readonly INotificationService _notifications;
    private readonly IShiprocketService _shiprocket;
    private readonly IInvoiceService _invoices;
    private readonly IMemoryCache _cache;
    private readonly ILogger<OrdersController> _logger;

    public OrdersController(ApplicationDbContext db, IPaymentService payments, INotificationService notifications,
        IShiprocketService shiprocket, IInvoiceService invoices, IMemoryCache cache, ILogger<OrdersController> logger)
    {
        _db = db; _payments = payments; _notifications = notifications; _shiprocket = shiprocket;
        _invoices = invoices; _cache = cache; _logger = logger;
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    // Tax is informational only now (GST portion already baked into each product's price - see
    // product.GstPercent) - it is never added on top of Subtotal.
    //
    // Flat shipping fee below a cart-value threshold (see ShippingThreshold/ShippingFeeAmount
    // below): checked against the raw cart Subtotal, before any coupon/bundle/loyalty/gift-card
    // discount is applied - a coupon stacked just to dip under the threshold and dodge the fee
    // doesn't work, since by the time discount is known the threshold check has already run.
    private record Pricing(decimal Subtotal, decimal Discount, decimal Shipping, decimal Tax, decimal Total, Coupon? Coupon,
        bool FirstOrderApplied = false, decimal BundleDiscountAmount = 0, decimal? BundleDiscountPercent = null,
        int PointsRedeemed = 0, decimal PointsDiscountAmount = 0, int LoyaltyBalance = 0,
        Guid? GiftCardId = null, decimal GiftCardAmountRedeemed = 0, decimal GiftCardBalance = 0);

    // First-order offer: the FIRST10 coupon (a row in `coupons`, see 007_first10_coupon.sql) is applied automatically.
    private const string FirstOrderCode = "FIRST10";

    // Flat shipping fee for a cart below this value - strictly below-or-equal pays the fee, only
    // a subtotal strictly GREATER than this ships free (an order of exactly Rs. 649 still pays
    // Rs. 49). Shown on the cart page and at checkout (CartComponent/CheckoutComponent) so a
    // shopper sees it before paying, not as a surprise on the invoice.
    private const decimal ShippingThreshold = 649m;
    private const decimal ShippingFeeAmount = 49m;

    // Loyalty points: see LoyaltyTransaction's own doc comment for the ledger model. A point is
    // worth Rs. 0.5 as a checkout discount; redeeming fewer than 100 at once is ignored rather
    // than rejected (keeps a redeem-amount slider smooth); redemption can't cover more than half
    // of the order's subtotal, so a points-heavy order still pays something; a customer earns one
    // point per Rs. 100 of subtotal (not the discounted total - same "Subtotal is the basis"
    // convention CreateReferralCommissionIfApplicable already uses).
    private const decimal LoyaltyPointValue = 0.5m;
    private const int LoyaltyMinRedeem = 100;
    private const decimal LoyaltyMaxRedeemPercentOfSubtotal = 50m;
    private const decimal LoyaltyEarnDivisor = 100m;

    private async Task<int> GetLoyaltyBalance(Guid userId) =>
        await _db.LoyaltyTransactions.Where(t => t.UserId == userId).SumAsync(t => (int?)t.Points) ?? 0;

    /// <summary>
    /// Gift card balance is always the SUM of its ledger rows, never a cached column (same
    /// pattern as GetLoyaltyBalance/InventoryTransaction). A card must be ACTIVE and not expired
    /// to redeem - a not-found, disabled, or expired code returns an error message here, same as
    /// an invalid coupon code does (EvaluateCoupon), rather than silently being ignored the way
    /// an over-asked loyalty-points redemption is.
    /// </summary>
    private async Task<(bool valid, string message, decimal balance, GiftCard? giftCard)> EvaluateGiftCard(string code)
    {
        var normalized = code.Trim().ToUpperInvariant();
        var giftCard = await _db.GiftCards.FirstOrDefaultAsync(g => g.Code == normalized);
        if (giftCard is null) return (false, "Gift card code not found.", 0, null);
        if (giftCard.Status != "ACTIVE") return (false, "This gift card is no longer active.", 0, null);
        if (giftCard.ExpiresAt.HasValue && giftCard.ExpiresAt.Value < DateTime.UtcNow)
            return (false, "This gift card has expired.", 0, null);

        var balance = await _db.GiftCardTransactions.Where(t => t.GiftCardId == giftCard.Id).SumAsync(t => (decimal?)t.Amount) ?? 0;
        if (balance <= 0) return (false, "This gift card has no remaining balance.", 0, null);

        return (true, "OK", balance, giftCard);
    }

    /// <summary>A customer is "first time" until one of their orders has been paid.</summary>
    private Task<bool> IsFirstTimeBuyer(Guid userId) =>
        _db.Orders.AllAsync(o => o.UserId != userId || o.PaymentStatus != "SUCCESS");

    /// <summary>Same lifetime-spend definition AdminUsersController's "VIP" segment uses (sum of
    /// paid orders' TotalAmount) - see LoyaltyTierService for the thresholds this feeds into.
    /// excludeOrderId lets VerifyPayment ask "what tier were they at before this order" rather
    /// than one that's still being saved counting towards its own multiplier.</summary>
    private async Task<decimal> GetLifetimeSpend(Guid userId, Guid? excludeOrderId = null) =>
        await _db.Orders.Where(o => o.UserId == userId && o.PaymentStatus == "SUCCESS" && o.Id != excludeOrderId)
            .SumAsync(o => (decimal?)o.TotalAmount) ?? 0m;

    /// <summary>
    /// Single source of truth for order pricing, used by both the quote and checkout.
    /// Product prices (BasePrice/DiscountPrice/PriceOverride) are GST-inclusive, so GST is never
    /// added on top of Subtotal - Tax here is just the GST portion already included in Subtotal,
    /// backed out per line item from that product's own GstPercent, purely so the checkout page
    /// and invoice can show "GST (included): Rs. X" as a breakdown. Shipping is always free.
    /// </summary>
    private async Task<(Pricing? pricing, string? error)> ComputePricing(Cart cart, string? couponCode, Guid userId,
        int pointsToRedeem = 0, string? giftCardCode = null)
    {
        var subtotal = cart.Items.Sum(i =>
            (i.Variant!.PriceOverride ?? i.Variant.Product!.DiscountPrice ?? i.Variant.Product.BasePrice) * i.Quantity);

        // inclusivePrice * gstPercent / (100 + gstPercent) backs out the tax portion of a
        // GST-inclusive price - e.g. Rs. 105 at 5% GST means Rs. 5 of that is tax.
        var gstIncluded = cart.Items.Sum(i =>
        {
            var lineTotal = (i.Variant!.PriceOverride ?? i.Variant.Product!.DiscountPrice ?? i.Variant.Product.BasePrice) * i.Quantity;
            var gstPercent = i.Variant.Product.GstPercent;
            return Math.Round(lineTotal * gstPercent / (100 + gstPercent), 2);
        });

        decimal discount = 0;
        Coupon? coupon = null;
        if (!string.IsNullOrWhiteSpace(couponCode))
        {
            var (valid, message, amount, matchedCoupon) = await EvaluateCoupon(couponCode, subtotal, userId);
            if (!valid) return (null, message);
            discount = amount;
            coupon = matchedCoupon;
        }

        // FIRST10 is applied automatically for first-time buyers. It doesn't stack with another coupon:
        // the shopper gets whichever saves more.
        var firstOrderApplied = false;
        if (await IsFirstTimeBuyer(userId))
        {
            var (ok, _, firstAmount, firstCoupon) = await EvaluateCoupon(FirstOrderCode, subtotal, userId);
            if (ok && firstAmount > discount)
            {
                discount = Math.Round(firstAmount, 2);
                coupon = firstCoupon;
                firstOrderApplied = true;
            }
        }

        // "Buy more, save more": a cart-wide tier (see QuantityDiscountTier) applied on top of
        // and stacking additively with any coupon/first-order discount above - a promo like this
        // is meant to reward a bigger basket regardless of what else the shopper already has going.
        decimal bundleDiscountAmount = 0;
        decimal? bundleDiscountPercent = null;
        var totalQty = cart.Items.Sum(i => i.Quantity);
        var bestTier = await _db.QuantityDiscountTiers
            .Where(t => t.IsActive && t.MinQty <= totalQty)
            .OrderByDescending(t => t.MinQty)
            .FirstOrDefaultAsync();
        if (bestTier != null)
        {
            bundleDiscountAmount = Math.Round(subtotal * bestTier.DiscountPercent / 100, 2);
            bundleDiscountPercent = bestTier.DiscountPercent;
            discount += bundleDiscountAmount;
        }

        // Loyalty points redemption - stacks additively with everything above, same as the
        // bundle discount. Silently capped (never rejected) so an optimistic slider value from
        // the frontend, or a stale balance, just redeems less rather than failing checkout.
        var loyaltyBalance = await GetLoyaltyBalance(userId);
        var pointsRedeemed = 0;
        decimal pointsDiscountAmount = 0;
        if (pointsToRedeem > 0)
        {
            var requested = Math.Min(pointsToRedeem, loyaltyBalance);
            if (requested >= LoyaltyMinRedeem)
            {
                var maxValue = Math.Round(subtotal * LoyaltyMaxRedeemPercentOfSubtotal / 100m, 2);
                var requestedValue = requested * LoyaltyPointValue;
                if (requestedValue > maxValue)
                    requested = (int)Math.Floor(maxValue / LoyaltyPointValue);

                pointsRedeemed = requested;
                pointsDiscountAmount = Math.Round(pointsRedeemed * LoyaltyPointValue, 2);
                discount += pointsDiscountAmount;
            }
        }

        // Gift card / store credit - stacks additively with everything above, same as the
        // bundle discount and loyalty points. Unlike loyalty points, an explicitly entered
        // invalid/expired/empty-balance code is reported back as an error (same convention as
        // an invalid coupon code) rather than silently ignored, since a shopper typing in a
        // gift card code expects to be told if it didn't work.
        Guid? giftCardId = null;
        decimal giftCardAmountRedeemed = 0;
        decimal giftCardBalance = 0;
        if (!string.IsNullOrWhiteSpace(giftCardCode))
        {
            var (valid, message, balance, giftCard) = await EvaluateGiftCard(giftCardCode);
            if (!valid) return (null, message);
            giftCardBalance = balance;
            giftCardId = giftCard!.Id;

            // Always leave at least Rs. 1 payable through Razorpay rather than letting a gift
            // card fully zero out the order - the simplest way to avoid having to create a Rs. 0
            // payment-gateway order. A documented trade-off: a card bigger than one order's cost
            // just carries its remaining balance over to the shopper's next order.
            var payableBeforeGiftCard = subtotal - discount;
            var maxApplicable = Math.Max(0, payableBeforeGiftCard - 1);
            giftCardAmountRedeemed = Math.Round(Math.Min(giftCardBalance, maxApplicable), 2);
            discount += giftCardAmountRedeemed;
        }

        // Flat shipping fee below the threshold, checked against the raw Subtotal computed at
        // the top of this method - before coupon/bundle/loyalty/gift-card discount, see the
        // Pricing record's own doc comment for why. GST is NOT added here: it's already inside
        // subtotal (see gstIncluded above), so the total is subtotal minus discount plus shipping.
        // Silver/Gold loyalty tiers always ship free, overriding the threshold entirely - see
        // LoyaltyTierService.
        var tier = LoyaltyTierService.ComputeTier(await GetLifetimeSpend(userId));
        var shippingFee = (subtotal > ShippingThreshold || LoyaltyTierService.AlwaysFreeShipping(tier)) ? 0m : ShippingFeeAmount;
        var total = subtotal - discount + shippingFee;
        return (new Pricing(subtotal, discount, shippingFee, gstIncluded, total, coupon,
            firstOrderApplied, bundleDiscountAmount, bundleDiscountPercent,
            pointsRedeemed, pointsDiscountAmount, loyaltyBalance,
            giftCardId, giftCardAmountRedeemed, giftCardBalance), null);
    }

    private IQueryable<Cart> CartWithItems() => _db.Carts
        .Include(c => c.Items).ThenInclude(i => i.Variant).ThenInclude(v => v!.Product)
        .Include(c => c.Items).ThenInclude(i => i.Variant).ThenInclude(v => v!.SizeLookup)
        .Include(c => c.Items).ThenInclude(i => i.Variant).ThenInclude(v => v!.ColorLookup);

    /// <summary>Full price breakdown for the checkout page, so the Pay button shows the real total.</summary>
    [HttpGet("quote/{sessionId}")]
    public async Task<IActionResult> Quote(string sessionId, [FromQuery] string? coupon, [FromQuery] int pointsToRedeem = 0,
        [FromQuery] string? giftCardCode = null)
    {
        var cart = await CartWithItems().FirstOrDefaultAsync(c => c.SessionId == sessionId);
        if (cart is null || cart.Items.Count == 0) return BadRequest("Cart is empty.");

        var (p, error) = await ComputePricing(cart, coupon, CurrentUserId, pointsToRedeem, giftCardCode);
        if (p is null) return BadRequest(error);
        return Ok(new
        {
            subtotal = p.Subtotal, discount = p.Discount, shipping = p.Shipping, tax = p.Tax, total = p.Total,
            firstOrderApplied = p.FirstOrderApplied,
            firstOrderPercent = p.FirstOrderApplied ? p.Coupon!.DiscountValue : (decimal?)null,
            bundleDiscountAmount = p.BundleDiscountAmount,
            bundleDiscountPercent = p.BundleDiscountPercent,
            pointsRedeemed = p.PointsRedeemed,
            pointsDiscountAmount = p.PointsDiscountAmount,
            loyaltyBalance = p.LoyaltyBalance,
            giftCardAmountRedeemed = p.GiftCardAmountRedeemed,
            giftCardBalance = p.GiftCardBalance
        });
    }

    /// <summary>Lets the storefront tell a new customer about the first-order offer right after login.</summary>
    [HttpGet("first-order-offer")]
    public async Task<IActionResult> FirstOrderOffer()
    {
        var userId = CurrentUserId;
        var coupon = await _db.Coupons.FirstOrDefaultAsync(c => c.Code == FirstOrderCode && c.IsActive
            && c.ValidFrom <= DateTime.UtcNow && c.ValidTo >= DateTime.UtcNow);
        var eligible = coupon is not null && await IsFirstTimeBuyer(userId)
            && !await _db.CouponRedemptions.AnyAsync(r => r.CouponId == coupon.Id && r.UserId == userId);
        return Ok(new
        {
            eligible,
            code = FirstOrderCode,
            percent = coupon?.DiscountValue ?? 0,
            minSubtotal = coupon is null ? 0 : Math.Floor(coupon.MinOrderAmount)
        });
    }

    [HttpPost("checkout/{sessionId}")]
    public async Task<IActionResult> Checkout(string sessionId, CheckoutRequest req)
    {
        var userId = CurrentUserId;

        // A login JWT stays valid for its own lifetime even if an admin blacklists the account
        // afterwards, so this is checked fresh against the DB on every checkout rather than
        // trusting the token alone. DEACTIVATED is not checked here - that status only blocks
        // signing back in (AuthController.Login); it doesn't log an already-signed-in user out
        // mid-session. BLACKLISTED is the hard stop, so it's blocked here too.
        var currentUser = await _db.Users.FindAsync(userId);
        if (currentUser is null || currentUser.Status == "BLACKLISTED")
            return StatusCode(403, new { message = "This account is not permitted to place orders. Please contact support." });

        var address = await _db.UserAddresses.FirstOrDefaultAsync(a => a.Id == req.AddressId && a.UserId == userId);
        if (address is null) return BadRequest("Shipping address not found for this account.");

        var cart = await CartWithItems().FirstOrDefaultAsync(c => c.SessionId == sessionId);
        if (cart is null || cart.Items.Count == 0) return BadRequest("Cart is empty.");

        // Referral code, validated up front just like a coupon code is - an unknown code or
        // the shopper's own code rejects checkout with a clear message instead of silently
        // being accepted and only quietly failing to earn a commission later. (The *qualifying*
        // checks - minimum order value, already-recorded, etc. - still happen later in
        // CreateReferralCommissionIfApplicable, since those aren't about the code being wrong.)
        string? referralCode = null;
        if (!string.IsNullOrWhiteSpace(req.ReferralCode))
        {
            referralCode = req.ReferralCode.Trim().ToUpperInvariant();
            var referrer = await _db.Users.FirstOrDefaultAsync(u => u.ReferralCode == referralCode);
            if (referrer is null) return BadRequest("Referral code is invalid.");

            var isSelfReferral = referrer.Id == userId
                || (!string.IsNullOrWhiteSpace(currentUser.Phone) && !string.IsNullOrWhiteSpace(referrer.Phone)
                    && string.Equals(currentUser.Phone, referrer.Phone, StringComparison.OrdinalIgnoreCase))
                || (!string.IsNullOrWhiteSpace(currentUser.Email) && !string.IsNullOrWhiteSpace(referrer.Email)
                    && string.Equals(currentUser.Email, referrer.Email, StringComparison.OrdinalIgnoreCase));
            if (isSelfReferral) return BadRequest("You can't use your own referral code.");
        }

        foreach (var item in cart.Items)
            if (item.Variant!.StockQty < item.Quantity && !item.Variant.AllowPreorder)
                return BadRequest($"Insufficient stock for {item.Variant.Product!.Name}.");

        var (p, error) = await ComputePricing(cart, req.CouponCode, userId, req.PointsToRedeem, req.GiftCardCode);
        if (p is null) return BadRequest(error);

        // Reuse an unpaid order for the same cart contents instead of creating a duplicate
        // each time the shopper clicks Pay (closed popup, double-click, etc.).
        var cartKey = string.Join("|", cart.Items.OrderBy(i => i.VariantId).Select(i => $"{i.VariantId}:{i.Quantity}"));
        var pending = await _db.Orders.Include(o => o.Items)
            .Where(o => o.UserId == userId && o.Status == "PENDING_PAYMENT").ToListAsync();
        var order = pending.FirstOrDefault(o =>
            string.Join("|", o.Items.OrderBy(i => i.VariantId).Select(i => $"{i.VariantId}:{i.Quantity}")) == cartKey);

        if (order is null)
        {
            order = new Order
            {
                OrderNumber = $"TAF{DateTime.UtcNow:yyMMdd}{Random.Shared.Next(1000, 9999)}",
                UserId = userId,
                Status = "PENDING_PAYMENT",
                PaymentGateway = "RAZORPAY"
            };
            order.Items = cart.Items.Select(i => new OrderItem
            {
                VariantId = i.VariantId,
                ProductNameSnapshot = i.Variant!.Product!.Name,
                SizeSnapshot = i.Variant.SizeLookup?.Label,
                ColorSnapshot = i.Variant.ColorLookup?.Label,
                UnitPrice = i.Variant.PriceOverride ?? i.Variant.Product.DiscountPrice ?? i.Variant.Product.BasePrice,
                Quantity = i.Quantity,
                LineTotal = (i.Variant.PriceOverride ?? i.Variant.Product.DiscountPrice ?? i.Variant.Product.BasePrice) * i.Quantity,
                // Only true when this line actually needed the preorder exception to pass the
                // stock check above - a variant with AllowPreorder=true but enough real stock
                // right now is a perfectly ordinary in-stock sale, not a preorder.
                IsPreorder = i.Variant.AllowPreorder && i.Variant.StockQty < i.Quantity
            }).ToList();
            _db.Orders.Add(order);
            _db.OrderStatusHistories.Add(new OrderStatusHistory { OrderId = order.Id, Status = "PENDING_PAYMENT", Note = "Order placed" });
        }

        // Address, coupon and totals are refreshed in case they changed since the last attempt.
        order.ShippingAddressId = address.Id;
        order.Subtotal = p.Subtotal;
        order.DiscountAmount = p.Discount;
        order.CouponId = p.Coupon?.Id;
        order.ShippingFee = p.Shipping;
        order.TaxAmount = p.Tax;
        order.TotalAmount = p.Total;
        order.PaymentStatus = "PENDING";
        // Refer & Earn: just remembered here: the commission itself is only created once
        // payment actually succeeds, in VerifyPayment below. Already validated above.
        order.ReferralCode = referralCode;
        // Loyalty: same timing as the referral commission above - the points ledger row (both
        // the redemption debit and the earn credit) is only written once payment succeeds, in
        // VerifyPayment. PointsRedeemed here is the amount ComputePricing actually allowed
        // (already capped), not necessarily what the shopper's slider asked for.
        order.PointsRedeemed = p.PointsRedeemed;
        // Gift card: same timing convention as the referral code/loyalty points above - the
        // ledger debit (and, if the card never gets redeemed because payment fails, nothing at
        // all) is only written once payment succeeds, in VerifyPayment.
        order.GiftCardId = p.GiftCardId;
        order.GiftCardAmountRedeemed = p.GiftCardAmountRedeemed;
        await _db.SaveChangesAsync();

        var (rzpOrderId, keyId) = await _payments.CreateOrderAsync(p.Total, order.OrderNumber);
        order.PaymentRefId = rzpOrderId;
        await _db.SaveChangesAsync();

        return Ok(new CreateOrderResponse(order.Id, order.OrderNumber, order.TotalAmount, rzpOrderId, keyId));
    }

    /// <summary>Called by the frontend's Razorpay Checkout success handler.</summary>
    [HttpPost("verify-payment")]
    public async Task<IActionResult> VerifyPayment(VerifyPaymentRequest req)
    {
        var order = await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == req.OrderId && o.UserId == CurrentUserId);
        if (order is null) return NotFound();

        var valid = _payments.VerifySignature(req.RazorpayOrderId, req.RazorpayPaymentId, req.RazorpaySignature);
        if (!valid)
        {
            order.PaymentStatus = "FAILED";
            await _db.SaveChangesAsync();
            return BadRequest(new { message = "Payment verification failed." });
        }

        order.PaymentStatus = "SUCCESS";
        order.Status = "PAID";
        order.PaymentRefId = req.RazorpayPaymentId;
        _db.OrderStatusHistories.Add(new OrderStatusHistory { OrderId = order.Id, Status = "PAID", Note = "Payment received" });

        // Decrement stock now that payment is confirmed.
        foreach (var item in order.Items)
        {
            var variant = await _db.ProductVariants.FindAsync(item.VariantId);
            if (variant != null)
            {
                variant.StockQty -= item.Quantity;
                _db.InventoryTransactions.Add(new InventoryTransaction
                {
                    VariantId = variant.Id, ChangeQty = -item.Quantity, Reason = "SALE", ReferenceId = order.OrderNumber
                });
            }
        }

        if (order.CouponId.HasValue)
        {
            _db.CouponRedemptions.Add(new CouponRedemption
            {
                CouponId = order.CouponId.Value,
                UserId = order.UserId,
                OrderId = order.Id
            });
        }

        // Loyalty points: the redemption debit and the earn credit are both only written here,
        // once payment is actually confirmed - same timing as the coupon redemption above, so a
        // failed/abandoned payment never burns or awards points. Earn is based on Subtotal (the
        // pre-discount basket value), same convention as CreateReferralCommissionIfApplicable.
        if (order.PointsRedeemed > 0)
        {
            _db.LoyaltyTransactions.Add(new LoyaltyTransaction
            {
                UserId = order.UserId, OrderId = order.Id, Type = "REDEEMED", Points = -order.PointsRedeemed,
                Description = $"Redeemed at checkout - order {order.OrderNumber}"
            });
        }
        // Multiplier is based on the tier the shopper was AT before this order (excludes it,
        // since it isn't saved as SUCCESS yet at this point anyway) - same reasoning as the
        // shipping-fee tier check in ComputePricing, just evaluated at a different moment.
        var tierForEarn = LoyaltyTierService.ComputeTier(await GetLifetimeSpend(order.UserId));
        var earnedPoints = (int)Math.Floor(order.Subtotal / LoyaltyEarnDivisor * LoyaltyTierService.PointsMultiplierFor(tierForEarn));
        if (earnedPoints > 0)
        {
            _db.LoyaltyTransactions.Add(new LoyaltyTransaction
            {
                UserId = order.UserId, OrderId = order.Id, Type = "EARNED", Points = earnedPoints,
                Description = $"Earned on order {order.OrderNumber}"
            });
        }

        // Gift card: the redemption debit is only written here, once payment is actually
        // confirmed - same timing as the coupon redemption and loyalty points above, so a
        // failed/abandoned payment never burns gift card balance.
        if (order.GiftCardId.HasValue && order.GiftCardAmountRedeemed > 0)
        {
            _db.GiftCardTransactions.Add(new GiftCardTransaction
            {
                GiftCardId = order.GiftCardId.Value, OrderId = order.Id, Type = "REDEEMED",
                Amount = -order.GiftCardAmountRedeemed,
                Description = $"Redeemed at checkout - order {order.OrderNumber}"
            });
        }

        // Remove exactly the purchased items from the shopper's cart (matched by variant), so
        // anything they added afterwards stays put.
        if (!string.IsNullOrWhiteSpace(req.SessionId))
        {
            var purchased = order.Items.Select(i => i.VariantId).ToList();
            var cartId = await _db.Carts.Where(c => c.SessionId == req.SessionId)
                .Select(c => (Guid?)c.Id).FirstOrDefaultAsync();
            if (cartId.HasValue)
            {
                var cartItems = await _db.CartItems
                    .Where(ci => ci.CartId == cartId.Value && purchased.Contains(ci.VariantId))
                    .ToListAsync();
                _db.CartItems.RemoveRange(cartItems);
            }
        }

        await _db.SaveChangesAsync();

        // Everything below is a follow-up side effect, not the payment confirmation itself.
        // The order is already correctly saved as PAID above, so a bug or outage here (e.g.
        // SMTP/SMS misconfiguration) must never turn an already-successful payment into a
        // user-facing "verification failed" error. We log it so it's still visible in the
        // admin error log, but we don't let it fail the response to the customer.
        try
        {
            await CreateReferralCommissionIfApplicable(order);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create referral commission for order {OrderNumber}", order.OrderNumber);
        }

        try
        {
            var user = await _db.Users.FindAsync(order.UserId);
            if (user != null)
                await _notifications.SendOrderConfirmationAsync(order, user);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send order confirmation for order {OrderNumber}", order.OrderNumber);
        }

        return Ok(new { message = "Payment verified, order confirmed.", order.OrderNumber });
    }

    /// <summary>Paginated, filterable order history for the "My account" page. dateFrom/dateTo
    /// are plain dates (yyyy-MM-dd) - dateTo is treated as inclusive of that whole day, since the
    /// frontend sends a calendar date, not a timestamp. orderNumber is a case-insensitive partial
    /// match. No filters -&gt; every order of this shopper's, newest first.</summary>
    [HttpGet("my")]
    public async Task<IActionResult> MyOrders(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 10,
        [FromQuery] DateTime? dateFrom = null, [FromQuery] DateTime? dateTo = null,
        [FromQuery] string? orderNumber = null)
    {
        if (page < 1) page = 1;
        if (pageSize < 1 || pageSize > 50) pageSize = 10;

        var query = _db.Orders.Where(o => o.UserId == CurrentUserId);
        // placed_at is TIMESTAMPTZ; Npgsql rejects an Unspecified-Kind DateTime against it (the
        // dateFrom/dateTo query params parse with Kind=Unspecified), so it must be stamped Utc
        // before use in the query or every call here 500s.
        if (dateFrom.HasValue)
        {
            var from = DateTime.SpecifyKind(dateFrom.Value.Date, DateTimeKind.Utc);
            query = query.Where(o => o.PlacedAt >= from);
        }
        if (dateTo.HasValue)
        {
            var endExclusive = DateTime.SpecifyKind(dateTo.Value.Date.AddDays(1), DateTimeKind.Utc);
            query = query.Where(o => o.PlacedAt < endExclusive);
        }
        if (!string.IsNullOrWhiteSpace(orderNumber))
            query = query.Where(o => EF.Functions.ILike(o.OrderNumber, $"%{orderNumber.Trim()}%"));

        var totalCount = await query.CountAsync();
        var items = await query.OrderByDescending(o => o.PlacedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new OrderSummaryDto(o.Id, o.OrderNumber, o.TotalAmount, o.Status, o.PaymentStatus, o.PlacedAt))
            .ToListAsync();

        return Ok(new PagedResultDto<OrderSummaryDto>(items, totalCount, page, pageSize));
    }

    /// <summary>Full order view for the customer's tracking page (own orders only).</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> GetOrder(Guid id)
    {
        var order = await _db.Orders.Include(o => o.Items).Include(o => o.History)
            .FirstOrDefaultAsync(o => o.Id == id && o.UserId == CurrentUserId);
        if (order is null) return NotFound();

        var address = await _db.UserAddresses.FirstOrDefaultAsync(a => a.Id == order.ShippingAddressId);

        var variantIds = order.Items.Select(i => i.VariantId).ToList();
        var productInfo = await _db.ProductVariants.Where(v => variantIds.Contains(v.Id))
            .Select(v => new
            {
                v.Id,
                Slug = v.Product!.Slug,
                Img = v.Product.Images.OrderBy(im => im.SortOrder).Select(im => im.ThumbUrl).FirstOrDefault()
            }).ToDictionaryAsync(x => x.Id);

        var items = order.Items.Select(i =>
        {
            productInfo.TryGetValue(i.VariantId, out var info);
            return new OrderItemDto(i.ProductNameSnapshot, i.SizeSnapshot, i.ColorSnapshot, i.UnitPrice,
                i.Quantity, i.LineTotal, info?.Slug, info?.Img, i.IsPreorder);
        }).ToList();

        var dto = new OrderDetailDto(order.Id, order.OrderNumber, order.Status, order.PaymentStatus, order.PlacedAt,
            order.Subtotal, order.DiscountAmount, order.ShippingFee, order.TaxAmount, order.TotalAmount,
            order.CourierName, order.TrackingNumber, order.TrackingUrl, order.ShippedAt, order.DeliveredAt,
            address is null ? null : new OrderAddressDto(address.Line1, address.Line2, address.Landmark, address.City, address.State, address.Pincode),
            items,
            order.History.OrderBy(h => h.CreatedAt).Select(h => new OrderHistoryDto(h.Status, h.Note, h.CreatedAt)).ToList(),
            order.RefundId, order.RefundedAmount, order.RefundedAt);

        return Ok(dto);
    }

    /// <summary>
    /// "Reorder": re-adds this order's items to the given cart session at today's price/stock,
    /// rather than failing the whole thing the moment one line can't be fulfilled exactly as it
    /// was. A line is skipped entirely (nothing added) when its variant or product no longer
    /// exists or has been deactivated, or when it's out of stock and not a preorder variant;
    /// it's added at a REDUCED quantity (with a note) when some stock remains but less than was
    /// originally ordered. A preorder-enabled variant is always added at the full original
    /// quantity regardless of current stock, same as a fresh preorder sale would be. Price is
    /// deliberately not copied from the old order - the cart always prices at today's
    /// PriceOverride/DiscountPrice/BasePrice, same as adding it fresh from the product page.
    /// </summary>
    [HttpPost("{id:guid}/reorder")]
    public async Task<IActionResult> Reorder(Guid id, ReorderRequest req)
    {
        var order = await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id && o.UserId == CurrentUserId);
        if (order is null) return NotFound();
        if (string.IsNullOrWhiteSpace(req.SessionId)) return BadRequest(new { message = "Missing cart session." });

        var cart = await _db.Carts.FirstOrDefaultAsync(c => c.SessionId == req.SessionId);
        if (cart is null)
        {
            cart = new Cart { SessionId = req.SessionId };
            _db.Carts.Add(cart);
            await _db.SaveChangesAsync();
        }

        var variantIds = order.Items.Select(i => i.VariantId).Distinct().ToList();
        var variants = await _db.ProductVariants.Include(v => v.Product)
            .Where(v => variantIds.Contains(v.Id)).ToDictionaryAsync(v => v.Id);

        var addedCount = 0;
        var notes = new List<ReorderNoteDto>();

        foreach (var item in order.Items)
        {
            if (!variants.TryGetValue(item.VariantId, out var variant) || variant.Product is null
                || !variant.IsActive || !variant.Product.IsActive)
            {
                notes.Add(new ReorderNoteDto(item.ProductNameSnapshot, "No longer available"));
                continue;
            }

            if (variant.StockQty <= 0 && !variant.AllowPreorder)
            {
                notes.Add(new ReorderNoteDto(item.ProductNameSnapshot, "Out of stock"));
                continue;
            }

            var qtyToAdd = item.Quantity;
            if (!variant.AllowPreorder && variant.StockQty < qtyToAdd)
            {
                qtyToAdd = variant.StockQty;
                notes.Add(new ReorderNoteDto(item.ProductNameSnapshot, $"Only {qtyToAdd} of {item.Quantity} added - limited stock"));
            }

            var existingItem = await _db.CartItems.FirstOrDefaultAsync(ci => ci.CartId == cart.Id && ci.VariantId == item.VariantId);
            if (existingItem != null) existingItem.Quantity += qtyToAdd;
            else _db.CartItems.Add(new CartItem { CartId = cart.Id, VariantId = item.VariantId, Quantity = qtyToAdd });
            addedCount++;
        }

        cart.UpdatedAt = DateTime.UtcNow;
        cart.ReminderSentAt = null; // contents changed - re-arm the abandoned-cart reminder, same as CartController's own add/update/remove
        await _db.SaveChangesAsync();

        return Ok(new ReorderResultDto(addedCount, notes));
    }

    /// <summary>GST tax invoice PDF for the customer's own order, once payment has succeeded -
    /// an order that hasn't been paid for yet has nothing to invoice.</summary>
    [HttpGet("{id:guid}/invoice")]
    public async Task<IActionResult> Invoice(Guid id)
    {
        var order = await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id && o.UserId == CurrentUserId);
        if (order is null) return NotFound();
        if (order.PaymentStatus != "SUCCESS") return BadRequest(new { message = "Invoice is available once payment is confirmed." });

        var user = await _db.Users.FindAsync(CurrentUserId);
        var address = await _db.UserAddresses.FindAsync(order.ShippingAddressId);
        var pdf = _invoices.GenerateInvoice(order, user!, address);
        return File(pdf, "application/pdf", $"Invoice-{order.OrderNumber}.pdf");
    }

    private const int MaxAddressesPerUser = 5;

    /// <summary>Saved addresses for the account's own address picker, newest-saved last (default first).</summary>
    [HttpGet("addresses")]
    public async Task<IActionResult> ListAddresses()
    {
        var addresses = await _db.UserAddresses.Where(a => a.UserId == CurrentUserId)
            .OrderByDescending(a => a.IsDefault).ThenBy(a => a.Id)
            .Select(a => new UserAddressDto(a.Id, a.Label, a.Line1, a.Line2, a.Landmark, a.City, a.State, a.Pincode, a.Country, a.IsDefault))
            .ToListAsync();
        return Ok(addresses);
    }

    [HttpPost("addresses")]
    public async Task<IActionResult> AddAddress(AddressRequest req)
    {
        var userId = CurrentUserId;
        string Norm(string? v) => (v ?? "").Trim().ToLowerInvariant();

        var saved = await _db.UserAddresses.Where(a => a.UserId == userId).ToListAsync();

        // Reuse an identical saved address rather than inserting a duplicate on every attempt.
        var existing = saved.FirstOrDefault(a => Norm(a.Line1) == Norm(req.Line1) && Norm(a.Line2) == Norm(req.Line2)
                && Norm(a.City) == Norm(req.City) && Norm(a.State) == Norm(req.State) && Norm(a.Pincode) == Norm(req.Pincode));
        if (existing != null) return Ok(existing);

        if (saved.Count >= MaxAddressesPerUser)
            return BadRequest(new { message = $"You can save up to {MaxAddressesPerUser} addresses. Delete one from My account to add another." });

        var address = new UserAddress
        {
            UserId = userId, Label = req.Label, Line1 = req.Line1, Line2 = req.Line2, Landmark = req.Landmark,
            City = req.City, State = req.State, Pincode = req.Pincode, Country = req.Country,
            IsDefault = saved.Count == 0 // the first address a customer saves becomes their default
        };
        _db.UserAddresses.Add(address);
        await _db.SaveChangesAsync();
        return Ok(address);
    }

    /// <summary>Edits a saved address in place (used by both the checkout address picker and the
    /// Profile page's address book) - same shape as AddAddress, just updating an existing row
    /// instead of inserting a new one, so the address keeps its Id (and any order already placed
    /// against it still points at the same, now-updated, row).</summary>
    [HttpPut("addresses/{id:guid}")]
    public async Task<IActionResult> UpdateAddress(Guid id, AddressRequest req)
    {
        var address = await _db.UserAddresses.FirstOrDefaultAsync(a => a.Id == id && a.UserId == CurrentUserId);
        if (address is null) return NotFound();

        address.Label = req.Label;
        address.Line1 = req.Line1;
        address.Line2 = req.Line2;
        address.Landmark = req.Landmark;
        address.City = req.City;
        address.State = req.State;
        address.Pincode = req.Pincode;
        address.Country = req.Country;
        await _db.SaveChangesAsync();
        return Ok(address);
    }

    /// <summary>Lets a customer free up a slot once they've hit the 5-address cap.</summary>
    [HttpDelete("addresses/{id:guid}")]
    public async Task<IActionResult> DeleteAddress(Guid id)
    {
        var address = await _db.UserAddresses.FirstOrDefaultAsync(a => a.Id == id && a.UserId == CurrentUserId);
        if (address is null) return NotFound();
        _db.UserAddresses.Remove(address);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>
    /// Retry payment for an order that was created but never paid (popup closed, payment
    /// failed, etc.). Creates a fresh Razorpay order for the same amount and returns the
    /// same shape as checkout so the frontend can reopen Razorpay. Stock is re-checked
    /// because it isn't reserved until payment succeeds.
    /// </summary>
    [HttpPost("{orderId:guid}/pay")]
    public async Task<IActionResult> PayExistingOrder(Guid orderId)
    {
        var order = await _db.Orders.Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == orderId && o.UserId == CurrentUserId);
        if (order is null) return NotFound();
        if (order.PaymentStatus == "SUCCESS" || order.Status != "PENDING_PAYMENT" && order.Status != "PAYMENT_FAILED")
            return BadRequest("This order is not awaiting payment.");

        foreach (var item in order.Items)
        {
            var variant = await _db.ProductVariants.FindAsync(item.VariantId);
            if (variant is null || (variant.StockQty < item.Quantity && !variant.AllowPreorder))
                return BadRequest($"{item.ProductNameSnapshot} is no longer available in the requested quantity.");
        }

        var (rzpOrderId, keyId) = await _payments.CreateOrderAsync(order.TotalAmount, order.OrderNumber);
        order.PaymentRefId = rzpOrderId;
        order.PaymentStatus = "PENDING";
        await _db.SaveChangesAsync();

        return Ok(new CreateOrderResponse(order.Id, order.OrderNumber, order.TotalAmount, rzpOrderId, keyId));
    }

    /// <summary>
    /// Customer self-cancel: while the order is PENDING_PAYMENT (never paid - e.g. the Razorpay
    /// popup was closed or the payment failed), PAID or PACKED - once it's SHIPPED or DELIVERED,
    /// the courier is already involved, so Returns is the right flow instead. If Shiprocket
    /// already has a shipment on this order (status was PACKED), its cancel API is called too so
    /// the pickup doesn't still go ahead; a failure there doesn't block the cancellation itself,
    /// it's just reported back so admin can cancel it by hand in Shiprocket's dashboard as a
    /// fallback - same philosophy as the shipment-creation call.
    /// This only flips the order's status; it does NOT auto-refund - admin reviews and issues
    /// the refund from the Orders screen (AdminOrdersController.IssueRefund), same as a
    /// return's refund is a separate, deliberate admin action. There's nothing to refund at all
    /// for a PENDING_PAYMENT order, since money was never actually taken - see the refund-note
    /// logic at the bottom of this method.
    /// </summary>
    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> CancelOrder(Guid id, CancelOrderRequest req)
    {
        var order = await _db.Orders.FirstOrDefaultAsync(o => o.Id == id && o.UserId == CurrentUserId);
        if (order is null) return NotFound();

        if (order.Status != "PENDING_PAYMENT" && order.Status != "PAID" && order.Status != "PACKED")
            return BadRequest(new { message = "This order can no longer be cancelled online - once it's shipped, please file a return instead." });

        string? shiprocketError = null;
        if (!string.IsNullOrWhiteSpace(order.ShiprocketOrderId))
        {
            try
            {
                await _shiprocket.CancelShipmentAsync(order.ShiprocketOrderId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Shiprocket cancel failed for order {OrderNumber}", order.OrderNumber);
                shiprocketError = "Your order was cancelled, but we couldn't auto-cancel the courier pickup - our team will handle that manually.";
            }
        }

        order.Status = "CANCELLED";
        _db.OrderStatusHistories.Add(new OrderStatusHistory
        {
            OrderId = order.Id,
            Status = "CANCELLED",
            Note = string.IsNullOrWhiteSpace(req.Reason) ? "Cancelled by customer" : $"Cancelled by customer: {req.Reason.Trim()}"
        });

        // Refer & Earn: mirrors AdminOrdersController's own cancel/return handling - flags any
        // already-paid commission for clawback rather than letting it ride on a cancelled order.
        var referralOrder = await _db.ReferralOrders.FirstOrDefaultAsync(r => r.OrderId == order.Id);
        if (referralOrder != null) referralOrder.Status = "CANCELLED";

        _cache.Remove(ProductAggregateCacheKeys.BestsellerIds);

        await _db.SaveChangesAsync();

        var buyer = await _db.Users.FindAsync(order.UserId);
        if (buyer != null) await _notifications.SendOrderCancelledAsync(order, buyer);

        // Only PAID/PACKED orders actually took money (PaymentStatus is SUCCESS by the time
        // Status reaches either of those) - a PENDING_PAYMENT order was never charged, so there's
        // nothing to refund and saying there is would just confuse the customer.
        var refundNote = order.PaymentStatus == "SUCCESS"
            ? " Your payment will be refunded to your original payment method within 5-7 working days."
            : "";
        return Ok(new { message = (shiprocketError ?? "Order cancelled.") + refundNote });
    }

    [HttpPost("apply-coupon")]
    [AllowAnonymous]
    public async Task<IActionResult> ApplyCouponPreview(ApplyCouponRequest req)
    {
        // Preview-only endpoint used on the cart page before login; final validation
        // (including per-user usage limit) happens again server-side during checkout.
        var coupon = await _db.Coupons.FirstOrDefaultAsync(c => c.Code == req.Code.ToUpperInvariant() && c.IsActive);
        if (coupon is null || DateTime.UtcNow < coupon.ValidFrom || DateTime.UtcNow > coupon.ValidTo)
            return Ok(new ApplyCouponResponse(false, "Coupon is invalid or expired.", 0));
        if (req.CartSubtotal < coupon.MinOrderAmount)
            return Ok(new ApplyCouponResponse(false, $"Minimum order amount is INR {coupon.MinOrderAmount}.", 0));

        var discount = coupon.DiscountType == "PERCENT"
            ? Math.Min(req.CartSubtotal * coupon.DiscountValue / 100, coupon.MaxDiscountAmount ?? decimal.MaxValue)
            : coupon.DiscountValue;

        return Ok(new ApplyCouponResponse(true, "Coupon applied.", discount));
    }

    private async Task<(bool valid, string message, decimal discount, Coupon? coupon)> EvaluateCoupon(
        string code, decimal subtotal, Guid userId)
    {
        var coupon = await _db.Coupons.FirstOrDefaultAsync(c => c.Code == code.ToUpperInvariant() && c.IsActive);
        if (coupon is null) return (false, "Coupon not found.", 0, null);
        if (coupon.Code == FirstOrderCode && !await IsFirstTimeBuyer(userId))
            return (false, "This code is only for your first order.", 0, null);
        if (DateTime.UtcNow < coupon.ValidFrom || DateTime.UtcNow > coupon.ValidTo) return (false, "Coupon expired.", 0, null);
        if (subtotal < coupon.MinOrderAmount) return (false, $"Minimum order amount is INR {coupon.MinOrderAmount}.", 0, null);

        var userRedemptions = await _db.CouponRedemptions.CountAsync(r => r.CouponId == coupon.Id && r.UserId == userId);
        if (userRedemptions >= coupon.UsageLimitPerUser) return (false, "Coupon usage limit reached for this account.", 0, null);

        if (coupon.UsageLimitTotal.HasValue)
        {
            var total = await _db.CouponRedemptions.CountAsync(r => r.CouponId == coupon.Id);
            if (total >= coupon.UsageLimitTotal.Value) return (false, "Coupon has been fully redeemed.", 0, null);
        }

        var discount = coupon.DiscountType == "PERCENT"
            ? Math.Min(subtotal * coupon.DiscountValue / 100, coupon.MaxDiscountAmount ?? decimal.MaxValue)
            : coupon.DiscountValue;

        return (true, "OK", discount, coupon);
    }

    private const decimal ReferralMinOrderValue = 1000m;
    private const decimal ReferralCommissionRate = 5m;

    /// <summary>
    /// Refer & Earn: called once a payment is confirmed. Resolves order.ReferralCode to its
    /// owning user and, if everything checks out, records a pending commission - never shown
    /// to the buyer, and silently skipped (never blocks the order) if the code is missing,
    /// unknown, the order doesn't clear the minimum order value, or the buyer is the same
    /// person as the referrer, whether that's the same account, the same phone number, or
    /// the same email address (covers someone logging out and checking out again, or
    /// checking out as a guest, with their own contact info).
    /// </summary>
    private async Task<bool> CreateReferralCommissionIfApplicable(Order order)
    {
        if (string.IsNullOrWhiteSpace(order.ReferralCode)) return false;
        if (await _db.ReferralOrders.AnyAsync(r => r.OrderId == order.Id)) return false; // already recorded
        if (order.Subtotal <= ReferralMinOrderValue) return false; // below the qualifying order value

        var referrer = await _db.Users.FirstOrDefaultAsync(u => u.ReferralCode == order.ReferralCode);
        if (referrer is null) return false; // unknown code

        var buyer = await _db.Users.FindAsync(order.UserId);
        var isSelfReferral = referrer.Id == order.UserId
            || (buyer is not null && !string.IsNullOrWhiteSpace(buyer.Phone)
                && string.Equals(buyer.Phone, referrer.Phone, StringComparison.OrdinalIgnoreCase))
            || (buyer is not null && !string.IsNullOrWhiteSpace(buyer.Email) && !string.IsNullOrWhiteSpace(referrer.Email)
                && string.Equals(buyer.Email, referrer.Email, StringComparison.OrdinalIgnoreCase));
        if (isSelfReferral) return false;

        var rate = ReferralCommissionRate;
        var commission = Math.Round(order.Subtotal * rate / 100m, 2);

        _db.ReferralOrders.Add(new ReferralOrder
        {
            OrderId = order.Id, ReferrerUserId = referrer.Id, BuyerUserId = order.UserId, Code = order.ReferralCode,
            OrderValue = order.Subtotal, CommissionRate = rate, CommissionAmount = commission, Status = "PENDING"
        });
        await _db.SaveChangesAsync();
        return true;
    }
}
