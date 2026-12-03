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
/// Refer & Earn, customer side. A logged-in shopper gets one personal code (created lazily
/// the first time they open this page), shares it as a link or says it out loud, and earns
/// 5%/10% commission on orders placed through it - see OrdersController for where the
/// commission itself is computed and recorded, and AdminReferralsController for payouts.
/// </summary>
[ApiController]
[Route("api/referrals")]
[Authorize(Policy = "CustomerOnly")]
public class ReferralsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IBankDetailsCipher _cipher;
    private readonly IConfiguration _config;

    public ReferralsController(ApplicationDbContext db, IBankDetailsCipher cipher, IConfiguration config)
    {
        _db = db; _cipher = cipher; _config = config;
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>7-day grace period after delivery before a commission becomes payable - mirrors
    /// the storefront's own return window.</summary>
    private const int GraceDays = 7;

    /// <summary>TotalEarned/PendingAmount are always computed over every referred order ever -
    /// the paging/date/order-ID filters below only narrow and paginate the Orders list itself,
    /// same convention as OrdersController.MyOrders.</summary>
    [HttpGet("me")]
    public async Task<IActionResult> Me(
        [FromQuery] int page = 1, [FromQuery] int pageSize = 10,
        [FromQuery] DateTime? dateFrom = null, [FromQuery] DateTime? dateTo = null,
        [FromQuery] string? orderNumber = null)
    {
        if (page < 1) page = 1;
        if (pageSize < 1 || pageSize > 50) pageSize = 10;

        var user = await _db.Users.FindAsync(CurrentUserId);
        if (user is null) return NotFound();

        if (string.IsNullOrWhiteSpace(user.ReferralCode))
        {
            user.ReferralCode = await GenerateUniqueCode(user.FullName);
            await _db.SaveChangesAsync();
        }

        var bank = await _db.ReferralBankDetails.FirstOrDefaultAsync(b => b.UserId == user.Id);
        var bankDto = bank is null ? null : new ReferralBankDetailDto(bank.AccountHolderName, $"••••{bank.AccountNumberLast4}", bank.Ifsc);

        var allRows = await _db.ReferralOrders.Where(r => r.ReferrerUserId == user.Id).ToListAsync();
        var totalEarned = allRows.Where(r => r.Status == "PAID").Sum(r => r.CommissionAmount);
        var pending = allRows.Where(r => r.Status == "PENDING").Sum(r => r.CommissionAmount);

        var filtered = _db.ReferralOrders.Where(r => r.ReferrerUserId == user.Id).Include(r => r.Order).AsQueryable();
        // placed_at is TIMESTAMPTZ; Npgsql rejects an Unspecified-Kind DateTime against it (the
        // dateFrom/dateTo query params parse with Kind=Unspecified), so it must be stamped Utc
        // before use in the query or every call here 500s.
        if (dateFrom.HasValue)
        {
            var from = DateTime.SpecifyKind(dateFrom.Value.Date, DateTimeKind.Utc);
            filtered = filtered.Where(r => r.Order!.PlacedAt >= from);
        }
        if (dateTo.HasValue)
        {
            var endExclusive = DateTime.SpecifyKind(dateTo.Value.Date.AddDays(1), DateTimeKind.Utc);
            filtered = filtered.Where(r => r.Order!.PlacedAt < endExclusive);
        }
        if (!string.IsNullOrWhiteSpace(orderNumber))
            filtered = filtered.Where(r => EF.Functions.ILike(r.Order!.OrderNumber, $"%{orderNumber.Trim()}%"));

        var ordersTotalCount = await filtered.CountAsync();
        var rows = await filtered.OrderByDescending(r => r.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync();

        var orderDtos = rows.Select(ToDto).ToList();

        // Referrals:StorefrontBaseUrl should be set to the real storefront domain in production.
        // Falls back to PublicBaseUrl if it's missing so we never silently hand out a relative link.
        var baseUrl = (_config["Referrals:StorefrontBaseUrl"] ?? _config["PublicBaseUrl"])?.TrimEnd('/') ?? "";
        var shareUrl = $"{baseUrl}/shop?ref={user.ReferralCode}";

        return Ok(new ReferralSummaryDto(user.ReferralCode!, shareUrl, bankDto, totalEarned, pending, orderDtos, ordersTotalCount));
    }

    [HttpPut("bank-details")]
    public async Task<IActionResult> SaveBankDetails(SaveBankDetailRequest req)
    {
        var accountNumber = (req.AccountNumber ?? "").Trim();
        if (accountNumber.Length < 6 || !accountNumber.All(char.IsDigit))
            return BadRequest(new { message = "Enter a valid bank account number." });
        if (string.IsNullOrWhiteSpace(req.AccountHolderName) || req.AccountHolderName.Trim().Length < 2)
            return BadRequest(new { message = "Enter the account holder's name." });
        var ifsc = (req.Ifsc ?? "").Trim().ToUpperInvariant();
        if (ifsc.Length != 11)
            return BadRequest(new { message = "Enter a valid 11-character IFSC code." });

        var userId = CurrentUserId;
        var existing = await _db.ReferralBankDetails.FirstOrDefaultAsync(b => b.UserId == userId);
        var encrypted = _cipher.Encrypt(accountNumber);
        var last4 = accountNumber[^4..];

        if (existing is null)
        {
            _db.ReferralBankDetails.Add(new ReferralBankDetail
            {
                UserId = userId, AccountHolderName = req.AccountHolderName.Trim(),
                AccountNumberEncrypted = encrypted, AccountNumberLast4 = last4, Ifsc = ifsc
            });
        }
        else
        {
            existing.AccountHolderName = req.AccountHolderName.Trim();
            existing.AccountNumberEncrypted = encrypted;
            existing.AccountNumberLast4 = last4;
            existing.Ifsc = ifsc;
            existing.UpdatedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync();
        return Ok(new ReferralBankDetailDto(req.AccountHolderName.Trim(), $"••••{last4}", ifsc));
    }

    private ReferralOrderDto ToDto(ReferralOrder r)
    {
        var order = r.Order!;
        DateTime? eligibleAt = order.DeliveredAt?.AddDays(GraceDays);
        var display = r.Status switch
        {
            "CANCELLED" => "CANCELLED",
            "PAID" => "PAID",
            _ when order.Status is "CANCELLED" or "RETURNED" => "CANCELLED",
            _ when order.DeliveredAt is null => "AWAITING_DELIVERY",
            _ when DateTime.UtcNow < eligibleAt => "GRACE_PERIOD",
            _ => "ELIGIBLE"
        };
        return new ReferralOrderDto(r.Id, order.OrderNumber, order.PlacedAt, order.Status,
            r.OrderValue, r.CommissionRate, r.CommissionAmount, display, eligibleAt, r.PaidAt);
    }

    /// <summary>First name (letters only, falls back to "MEMBER") + 4 random digits, retried
    /// on the rare collision.</summary>
    private async Task<string> GenerateUniqueCode(string? fullName)
    {
        var namePart = new string((fullName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(string.Empty).Where(char.IsLetter).ToArray()).ToUpperInvariant();
        if (namePart.Length < 3) namePart = "MEMBER";
        if (namePart.Length > 10) namePart = namePart[..10];

        for (var attempt = 0; attempt < 20; attempt++)
        {
            var candidate = $"{namePart}{Random.Shared.Next(1000, 9999)}";
            if (!await _db.Users.AnyAsync(u => u.ReferralCode == candidate)) return candidate;
        }
        // Astronomically unlikely to ever be reached, but never leave a user without a code.
        return $"{namePart}{Guid.NewGuid():N}"[..16];
    }
}
