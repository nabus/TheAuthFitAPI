using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Customer-facing gift card purchase + balance lookup. Buying a gift card is a real payment
/// (not tied to a cart/order), so it mirrors OrdersController's own Razorpay flow one-to-one:
/// Purchase opens a Razorpay order against a PENDING_PAYMENT GiftCard row, VerifyPayment
/// confirms the signature and only then flips it ACTIVE and writes the ISSUED ledger row - same
/// "discount computed at checkout, side-effect recorded at payment confirmation" timing used
/// everywhere else in this codebase (coupons, referrals, loyalty points). Redeeming a gift card
/// at checkout lives in OrdersController instead (see ComputePricing/EvaluateGiftCard), since
/// that's part of normal order pricing, not a gift-card-specific action.
/// </summary>
[ApiController]
[Route("api/giftcards")]
public class GiftCardsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IPaymentService _payments;
    private readonly INotificationService _notifications;
    private readonly ILogger<GiftCardsController> _logger;

    public GiftCardsController(ApplicationDbContext db, IPaymentService payments, INotificationService notifications,
        ILogger<GiftCardsController> logger)
    {
        _db = db; _payments = payments; _notifications = notifications; _logger = logger;
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private const decimal MinAmount = 100m;
    private const decimal MaxAmount = 25000m;

    /// <summary>12 chars from an unambiguous alphabet (no 0/O/1/I), grouped TFA-XXXX-XXXX for
    /// readability - re-rolled on the rare collision rather than rejecting the purchase.</summary>
    private async Task<string> GenerateUniqueCodeAsync()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var chars = new char[8];
            for (var i = 0; i < chars.Length; i++) chars[i] = alphabet[Random.Shared.Next(alphabet.Length)];
            var code = $"TFA-{new string(chars, 0, 4)}-{new string(chars, 4, 4)}";
            if (!await _db.GiftCards.AnyAsync(g => g.Code == code)) return code;
        }
        throw new InvalidOperationException("Could not generate a unique gift card code.");
    }

    [HttpPost("purchase")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> Purchase(GiftCardPurchaseRequest req)
    {
        if (req.Amount < MinAmount || req.Amount > MaxAmount)
            return BadRequest(new { message = $"Gift card amount must be between Rs. {MinAmount:0} and Rs. {MaxAmount:0}." });
        if (string.IsNullOrWhiteSpace(req.RecipientEmail))
            return BadRequest(new { message = "A recipient email is required." });

        var giftCard = new GiftCard
        {
            Code = await GenerateUniqueCodeAsync(),
            InitialValue = req.Amount,
            Status = "PENDING_PAYMENT",
            PurchasedByUserId = CurrentUserId,
            RecipientEmail = req.RecipientEmail.Trim(),
            RecipientName = req.RecipientName?.Trim(),
            SenderName = req.SenderName?.Trim(),
            Message = req.Message?.Trim(),
            // A year is a generous, simple default - no product requirement drove this number,
            // it's just long enough that nobody loses a gift over a forgotten redemption window.
            ExpiresAt = DateTime.UtcNow.AddYears(1)
        };
        _db.GiftCards.Add(giftCard);
        await _db.SaveChangesAsync();

        var (rzpOrderId, keyId) = await _payments.CreateOrderAsync(req.Amount, $"GC{giftCard.Id:N}".Substring(0, 20));
        giftCard.PaymentRefId = rzpOrderId;
        await _db.SaveChangesAsync();

        return Ok(new GiftCardPurchaseResponse(giftCard.Id, req.Amount, rzpOrderId, keyId));
    }

    [HttpPost("verify-payment")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> VerifyPayment(VerifyGiftCardPaymentRequest req)
    {
        var giftCard = await _db.GiftCards.FirstOrDefaultAsync(g => g.Id == req.GiftCardId && g.PurchasedByUserId == CurrentUserId);
        if (giftCard is null) return NotFound();
        if (giftCard.Status != "PENDING_PAYMENT") return BadRequest(new { message = "This gift card purchase was already processed." });

        var valid = _payments.VerifySignature(req.RazorpayOrderId, req.RazorpayPaymentId, req.RazorpaySignature);
        if (!valid) return BadRequest(new { message = "Payment verification failed." });

        giftCard.Status = "ACTIVE";
        giftCard.PaymentRefId = req.RazorpayPaymentId;
        _db.GiftCardTransactions.Add(new GiftCardTransaction
        {
            GiftCardId = giftCard.Id, Type = "ISSUED", Amount = giftCard.InitialValue,
            Description = "Purchased online"
        });
        await _db.SaveChangesAsync();

        try
        {
            var buyer = await _db.Users.FindAsync(CurrentUserId);
            var fromLine = string.IsNullOrWhiteSpace(giftCard.SenderName) ? (buyer?.FullName ?? "A friend") : giftCard.SenderName;
            var messageLine = string.IsNullOrWhiteSpace(giftCard.Message) ? "" : $"<p style=\"font-style:italic\">\"{System.Net.WebUtility.HtmlEncode(giftCard.Message)}\"</p>";
            var body = $@"<p>Hi {System.Net.WebUtility.HtmlEncode(giftCard.RecipientName ?? "there")},</p>
<p>{System.Net.WebUtility.HtmlEncode(fromLine)} sent you a The Auth Fit gift card worth Rs. {giftCard.InitialValue:0}!</p>
{messageLine}
<p style=""font-size:20px;font-weight:bold;letter-spacing:1px"">{giftCard.Code}</p>
<p>Enter this code at checkout on theauthfit.com to redeem it. It's valid until {giftCard.ExpiresAt:MMMM d, yyyy}.</p>";
            await _notifications.SendEmailAsync(giftCard.RecipientEmail!, "You've received a The Auth Fit gift card!", body);
        }
        catch (Exception ex)
        {
            // Same philosophy as OrdersController.VerifyPayment: the payment already succeeded
            // and the card is already ACTIVE/redeemable, so an email outage must never turn an
            // already-successful purchase into a user-facing error - it's just logged instead.
            _logger.LogError(ex, "Failed to email gift card {Code} to recipient", giftCard.Code);
        }

        return Ok(new { message = "Gift card purchased and sent.", giftCard.Code });
    }

    /// <summary>Anonymous, code-only balance check - also used by the checkout page before it
    /// commits to redeeming a code (OrdersController.ComputePricing does the actual redemption
    /// and re-validates independently; this is just a convenience preview).</summary>
    [HttpGet("balance/{code}")]
    [AllowAnonymous]
    public async Task<IActionResult> Balance(string code)
    {
        var normalized = code.Trim().ToUpperInvariant();
        var giftCard = await _db.GiftCards.FirstOrDefaultAsync(g => g.Code == normalized);
        if (giftCard is null) return Ok(new GiftCardBalanceDto(false, null, 0, null, null));

        var balance = await _db.GiftCardTransactions.Where(t => t.GiftCardId == giftCard.Id).SumAsync(t => (decimal?)t.Amount) ?? 0;
        return Ok(new GiftCardBalanceDto(true, giftCard.Code, balance, giftCard.Status, giftCard.ExpiresAt));
    }
}
