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

    /// <summary>The cards THIS user has bought (not cards gifted to them - there's no concept
    /// of "my received cards" since redemption is just by code at checkout, same as a coupon).
    /// Newest first; balance is the live SUM() over each card's ledger, same as every other
    /// gift card read in this codebase.</summary>
    [HttpGet("mine")]
    [Authorize(Policy = "CustomerOnly")]
    public async Task<IActionResult> Mine()
    {
        var cards = await _db.GiftCards.Where(g => g.PurchasedByUserId == CurrentUserId)
            .OrderByDescending(g => g.CreatedAt).ToListAsync();
        var cardIds = cards.Select(c => c.Id).ToList();
        var balances = await _db.GiftCardTransactions.Where(t => cardIds.Contains(t.GiftCardId))
            .GroupBy(t => t.GiftCardId).Select(g => new { g.Key, Balance = g.Sum(t => t.Amount) })
            .ToDictionaryAsync(x => x.Key, x => x.Balance);

        var items = cards.Select(c => new MyGiftCardListItemDto(
            c.Id, c.Code, c.InitialValue, balances.GetValueOrDefault(c.Id, 0), c.Status,
            c.RecipientEmail, c.RecipientName, c.Message, c.ExpiresAt, c.CreatedAt)).ToList();
        return Ok(items);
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
            var body = BuildGiftCardEmailHtml(
                recipientName: giftCard.RecipientName,
                fromLine: fromLine,
                amount: giftCard.InitialValue,
                code: giftCard.Code,
                message: giftCard.Message,
                // ExpiresAt is nullable on the entity (an admin-issued card can go without one),
                // but Purchase() above always sets it - this fallback only guards the type, it
                // should never actually be hit on this path.
                expiresAt: giftCard.ExpiresAt ?? DateTime.UtcNow.AddYears(1));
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

    /// <summary>
    /// Renders the gift card as an actual card graphic rather than a plain paragraph list - a
    /// dark gradient panel with the amount and code as the visual centerpiece. Built with a
    /// table-based layout and inline styles throughout (no &lt;style&gt; block, no border-radius
    /// reliance for correctness) because that's what survives Outlook/Gmail's stripped-down HTML
    /// rendering; the rounded corners are a progressive-enhancement nicety for clients that do
    /// support them; every variable piece of recipient-controlled or sender-controlled text is
    /// HTML-encoded before being spliced in.
    /// </summary>
    private static string BuildGiftCardEmailHtml(string? recipientName, string fromLine, decimal amount, string code, string? message, DateTime expiresAt)
    {
        // HtmlEncode has two overloads (string, and string+TextWriter), so the compiler can't
        // infer a delegate type from the bare method group - an explicit Func<> is required.
        Func<string?, string?> enc = System.Net.WebUtility.HtmlEncode;
        var greetingName = enc(string.IsNullOrWhiteSpace(recipientName) ? "there" : recipientName);
        var fromEncoded = enc(fromLine);
        var messageBlock = string.IsNullOrWhiteSpace(message) ? "" : $@"
          <tr>
            <td style=""padding:0 8px 28px 8px;"">
              <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f7f5f0;border-radius:10px;"">
                <tr>
                  <td style=""padding:18px 22px;font-family:Georgia,'Times New Roman',serif;font-size:15px;line-height:1.6;color:#4a4a4a;font-style:italic;"">
                    &ldquo;{enc(message)}&rdquo;
                  </td>
                </tr>
              </table>
            </td>
          </tr>";

        return $@"
<table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:#f0ede6;padding:32px 0;font-family:Arial,Helvetica,sans-serif;"">
  <tr>
    <td align=""center"">
      <table role=""presentation"" width=""520"" cellpadding=""0"" cellspacing=""0"" style=""width:520px;max-width:92vw;"">
        <tr>
          <td style=""padding:0 8px 18px 8px;font-size:15px;color:#2b2b2b;"">
            Hi {greetingName},<br/>
            <strong>{fromEncoded}</strong> sent you a The Auth Fit gift card.
          </td>
        </tr>
        <tr>
          <td style=""padding:0 8px;"">
            <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"" style=""background:linear-gradient(135deg,#1b1b2f 0%,#3a2d52 55%,#5a3a66 100%);background-color:#2a2140;border-radius:18px;overflow:hidden;"">
              <tr>
                <td style=""padding:30px 32px 22px 32px;"">
                  <table role=""presentation"" width=""100%"" cellpadding=""0"" cellspacing=""0"">
                    <tr>
                      <td style=""font-family:Arial,Helvetica,sans-serif;font-size:12px;letter-spacing:3px;color:#d8c9ee;text-transform:uppercase;"">The Auth Fit</td>
                      <td align=""right"" style=""font-family:Arial,Helvetica,sans-serif;font-size:12px;letter-spacing:2px;color:#d8c9ee;text-transform:uppercase;"">Gift Card</td>
                    </tr>
                  </table>
                </td>
              </tr>
              <tr>
                <td style=""padding:0 32px;"">
                  <div style=""font-family:Arial,Helvetica,sans-serif;font-size:42px;font-weight:bold;color:#ffffff;letter-spacing:1px;"">&#8377;{amount:0}</div>
                </td>
              </tr>
              <tr>
                <td style=""padding:26px 32px 30px 32px;"">
                  <table role=""presentation"" cellpadding=""0"" cellspacing=""0"" style=""background:rgba(255,255,255,0.12);border:1px dashed rgba(255,255,255,0.55);border-radius:10px;width:100%;"">
                    <tr>
                      <td align=""center"" style=""padding:14px 10px;font-family:'Courier New',monospace;font-size:22px;font-weight:bold;letter-spacing:3px;color:#ffffff;"">
                        {code}
                      </td>
                    </tr>
                  </table>
                </td>
              </tr>
            </table>
          </td>
        </tr>
        {messageBlock}
        <tr>
          <td style=""padding:0 8px;font-family:Arial,Helvetica,sans-serif;font-size:14px;line-height:1.6;color:#4a4a4a;"">
            Enter this code at checkout on <a href=""https://theauthfit.com"" style=""color:#5a3a66;font-weight:bold;"">theauthfit.com</a> to redeem it.
            It's valid until <strong>{expiresAt:MMMM d, yyyy}</strong>.
          </td>
        </tr>
      </table>
    </td>
  </tr>
</table>";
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
