using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Shopper-facing loyalty points: balance and transaction history. Points are earned/redeemed
/// as a side effect of checkout (see OrdersController.ComputePricing/VerifyPayment) - this
/// controller is read-only. The constants here (point value, min redeem, earn rate) must stay
/// in sync with OrdersController's own copies since there's no shared config source for them yet.
/// </summary>
[ApiController]
[Route("api/loyalty")]
[Authorize(Policy = "CustomerOnly")]
public class LoyaltyController : ControllerBase
{
    private const decimal PointValue = 0.5m;
    private const int MinRedeem = 100;
    private const decimal EarnDivisor = 100m;

    private readonly ApplicationDbContext _db;
    public LoyaltyController(ApplicationDbContext db) => _db = db;

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet("balance")]
    public async Task<IActionResult> Balance()
    {
        var balance = await _db.LoyaltyTransactions.Where(t => t.UserId == CurrentUserId).SumAsync(t => (int?)t.Points) ?? 0;

        var lifetimeSpend = await _db.Orders.Where(o => o.UserId == CurrentUserId && o.PaymentStatus == "SUCCESS")
            .SumAsync(o => (decimal?)o.TotalAmount) ?? 0m;
        var tier = LoyaltyTierService.ComputeTier(lifetimeSpend);
        decimal? nextTierSpend = tier switch
        {
            "BRONZE" => LoyaltyTierService.SilverThreshold - lifetimeSpend,
            "SILVER" => LoyaltyTierService.GoldThreshold - lifetimeSpend,
            _ => null // already at the top tier
        };

        return Ok(new LoyaltyBalanceDto(balance, PointValue, MinRedeem, EarnDivisor,
            tier, lifetimeSpend, nextTierSpend, LoyaltyTierService.PointsMultiplierFor(tier), LoyaltyTierService.AlwaysFreeShipping(tier)));
    }

    /// <summary>Newest first, capped at 100 rows - a shopper's own ledger is small enough that
    /// paging isn't worth the complexity yet.</summary>
    [HttpGet("history")]
    public async Task<IActionResult> History()
    {
        var items = await _db.LoyaltyTransactions
            .Where(t => t.UserId == CurrentUserId)
            .OrderByDescending(t => t.CreatedAt)
            .Take(100)
            .Select(t => new
            {
                t.Id, t.Type, t.Points, t.Description, t.CreatedAt,
                OrderNumber = t.OrderId == null ? null : _db.Orders.Where(o => o.Id == t.OrderId).Select(o => o.OrderNumber).FirstOrDefault()
            })
            .ToListAsync();

        var dtos = items.Select(t => new LoyaltyTransactionDto(t.Id, t.Type, t.Points, t.Description, t.CreatedAt, t.OrderNumber));
        return Ok(dtos);
    }
}
