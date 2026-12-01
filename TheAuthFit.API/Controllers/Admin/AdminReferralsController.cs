using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Refer & Earn, admin side. Lists every commission with its computed payout status, lets
/// admin read the referrer's bank details (a separate, deliberately narrow endpoint) only
/// when actually about to pay someone, and records a manual payout once it's been made.
/// </summary>
[ApiController]
[Route("api/admin/referrals")]
[Authorize(Policy = "AdminOnly")]
public class AdminReferralsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IBankDetailsCipher _cipher;

    public AdminReferralsController(ApplicationDbContext db, IBankDetailsCipher cipher)
    {
        _db = db; _cipher = cipher;
    }

    /// <summary>7-day grace period after delivery before a commission becomes payable.</summary>
    private const int GraceDays = 7;

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var rows = await _db.ReferralOrders
            .Include(r => r.Order)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync();

        if (rows.Count == 0) return Ok(new List<AdminReferralOrderDto>());

        var referrerIds = rows.Select(r => r.ReferrerUserId).Distinct().ToList();
        var buyerIds = rows.Select(r => r.BuyerUserId).Distinct().ToList();
        var userIds = referrerIds.Union(buyerIds).ToList();
        var users = await _db.Users.Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => u);

        var result = rows.Select(r =>
        {
            var order = r.Order!;
            var referrer = users.GetValueOrDefault(r.ReferrerUserId);
            var buyer = users.GetValueOrDefault(r.BuyerUserId);
            DateTime? eligibleAt = order.DeliveredAt?.AddDays(GraceDays);

            var wasEverPaid = r.PaidAt is not null;
            var display = r.Status switch
            {
                "PAID" => "PAID",
                "CANCELLED" => wasEverPaid ? "CANCELLED" : "CANCELLED",
                _ when order.Status is "CANCELLED" or "RETURNED" => "CANCELLED",
                _ when order.DeliveredAt is null => $"AWAITING_DELIVERY ({order.Status})",
                _ when DateTime.UtcNow < eligibleAt => "GRACE_PERIOD",
                _ => "ELIGIBLE"
            };
            var needsClawback = r.Status == "CANCELLED" && wasEverPaid;

            return new AdminReferralOrderDto(
                r.Id, order.OrderNumber,
                referrer?.FullName ?? "(deleted user)", referrer?.Phone ?? "-",
                r.Code,
                buyer?.FullName ?? "(deleted user)", buyer?.Phone ?? "-",
                r.OrderValue, r.CommissionRate, r.CommissionAmount,
                order.Status, order.DeliveredAt, eligibleAt, display, needsClawback,
                r.PaidAt, r.PayoutReference, r.CreatedAt);
        }).ToList();

        return Ok(result);
    }

    [HttpGet("{id:guid}/bank-details")]
    public async Task<IActionResult> GetBankDetails(Guid id)
    {
        var referralOrder = await _db.ReferralOrders.FindAsync(id);
        if (referralOrder is null) return NotFound();

        var bank = await _db.ReferralBankDetails.FirstOrDefaultAsync(b => b.UserId == referralOrder.ReferrerUserId);
        if (bank is null) return NotFound(new { message = "This referrer hasn't added bank details yet." });

        string accountNumber;
        try { accountNumber = _cipher.Decrypt(bank.AccountNumberEncrypted); }
        catch { return StatusCode(500, new { message = "Could not decrypt bank details." }); }

        return Ok(new AdminReferralBankDetailDto(bank.AccountHolderName, accountNumber, bank.Ifsc));
    }

    [HttpPatch("{id:guid}/paid")]
    public async Task<IActionResult> MarkPaid(Guid id, MarkReferralPaidRequest req)
    {
        var referralOrder = await _db.ReferralOrders.Include(r => r.Order).FirstOrDefaultAsync(r => r.Id == id);
        if (referralOrder is null) return NotFound();

        if (referralOrder.Status != "PENDING")
            return BadRequest(new { message = $"This commission is '{referralOrder.Status}', not pending - it can't be marked paid." });

        var order = referralOrder.Order!;
        if (order.Status is "CANCELLED" or "RETURNED")
            return BadRequest(new { message = "The underlying order was cancelled or returned - this commission shouldn't be paid." });
        if (order.DeliveredAt is null)
            return BadRequest(new { message = "The order hasn't been delivered yet." });
        if (DateTime.UtcNow < order.DeliveredAt.Value.AddDays(GraceDays))
            return BadRequest(new { message = $"Still inside the {GraceDays}-day grace period - not eligible yet." });
        if (string.IsNullOrWhiteSpace(req.PayoutReference))
            return BadRequest(new { message = "Enter a payout reference (e.g. a bank transfer UTR number)." });

        referralOrder.Status = "PAID";
        referralOrder.PaidAt = DateTime.UtcNow;
        referralOrder.PayoutReference = req.PayoutReference.Trim();
        await _db.SaveChangesAsync();

        return Ok(new { message = "Marked as paid." });
    }
}
