using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Admin customer-account management: search/filter every shopper, and deactivate (reversible
/// soft block - blocks login only) or blacklist (hard block - also blocks checkout) an account.
/// Viewing is open to any admin (AdminOnly); changing a status is restricted to AdminManage
/// (SUPERADMIN/ADMIN), same as every other destructive admin action - a SUPPORT-role admin can
/// see this page but not act on it.
/// </summary>
[ApiController]
[Route("api/admin/users")]
[Authorize(Policy = "AdminOnly")]
public class AdminUsersController : ControllerBase
{
    private static readonly string[] ValidStatuses = { "ACTIVE", "DEACTIVATED", "BLACKLISTED" };

    private readonly ApplicationDbContext _db;

    public AdminUsersController(ApplicationDbContext db)
    {
        _db = db;
    }

    private const int VipMinOrders = 5;
    private const decimal VipMinLifetimeSpend = 20000m;
    private const int AtRiskLapsedDays = 90;
    private static readonly string[] AllSegments = { "VIP", "AT_RISK", "REPEAT", "NEW", "NO_ORDERS" };

    /// <summary>Single source of truth for the "segment" label shown on the Users list and the
    /// summary strip above it - a customer's segment is derived purely from their order history,
    /// never stored, so it's always current. See AdminUserListItemDto's doc comment for the
    /// plain-English rule and priority order.</summary>
    private static string ComputeSegment(int orderCount, decimal totalSpent, DateTime? lastOrderAt)
    {
        if (orderCount == 0) return "NO_ORDERS";
        if (lastOrderAt.HasValue && lastOrderAt.Value < DateTime.UtcNow.AddDays(-AtRiskLapsedDays)) return "AT_RISK";
        if (orderCount >= VipMinOrders || totalSpent >= VipMinLifetimeSpend) return "VIP";
        if (orderCount >= 2) return "REPEAT";
        return "NEW";
    }

    /// <summary>Paged list, newest signup first. status is an exact-match filter; search matches
    /// name, phone or email; dateFrom/dateTo filter by signup date (CreatedAt); segment is an
    /// exact-match filter against the computed segment (see ComputeSegment) - applied in memory
    /// after paging the base query would be wrong (it'd filter only the current page), so when
    /// segment is set this loads every user's order stats up front instead of just the page's.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? search,
        [FromQuery] DateTime? dateFrom, [FromQuery] DateTime? dateTo, [FromQuery] string? segment,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = _db.Users.AsQueryable();

        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(u => u.Status == status);
        if (dateFrom.HasValue) query = query.Where(u => u.CreatedAt >= dateFrom.Value.Date);
        if (dateTo.HasValue) query = query.Where(u => u.CreatedAt < dateTo.Value.Date.AddDays(1));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(u =>
                (u.FullName != null && EF.Functions.ILike(u.FullName, $"%{term}%")) ||
                EF.Functions.ILike(u.Phone, $"%{term}%") ||
                (u.Email != null && EF.Functions.ILike(u.Email, $"%{term}%")));
        }

        var baseUsers = await query.OrderByDescending(u => u.CreatedAt)
            .Select(u => new
            {
                u.Id, u.Phone, u.Email, u.FullName, u.PhoneVerified, u.EmailVerified, u.CreatedAt,
                u.Status, u.StatusReason, u.StatusChangedAt, u.StatusChangedBy
            })
            .ToListAsync();

        var baseUserIds = baseUsers.Select(u => u.Id).ToList();
        var orderStats = await _db.Orders
            .Where(o => baseUserIds.Contains(o.UserId) && o.PaymentStatus == "SUCCESS")
            .GroupBy(o => o.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count(), Total = g.Sum(o => o.TotalAmount), LastOrderAt = g.Max(o => o.PlacedAt) })
            .ToDictionaryAsync(x => x.UserId);

        var withSegment = baseUsers.Select(u =>
        {
            orderStats.TryGetValue(u.Id, out var stats);
            var seg = ComputeSegment(stats?.Count ?? 0, stats?.Total ?? 0, stats?.LastOrderAt);
            return new { u, stats, seg };
        }).ToList();

        if (!string.IsNullOrWhiteSpace(segment))
            withSegment = withSegment.Where(x => x.seg == segment).ToList();

        var totalCount = withSegment.Count;
        var items = withSegment.Skip((page - 1) * pageSize).Take(pageSize)
            .Select(x => new AdminUserListItemDto(x.u.Id, x.u.Phone, x.u.Email, x.u.FullName, x.u.PhoneVerified, x.u.EmailVerified,
                x.u.CreatedAt, x.u.Status, x.u.StatusReason, x.u.StatusChangedAt, x.u.StatusChangedBy,
                x.stats?.Count ?? 0, x.stats?.Total ?? 0, x.seg));

        return Ok(new { items, totalCount, page, pageSize });
    }

    /// <summary>Counts every customer into each segment, ignoring the List filters above - the
    /// summary strip shown alongside the segment filter dropdown.</summary>
    [HttpGet("segments")]
    public async Task<IActionResult> Segments()
    {
        var userIds = await _db.Users.Select(u => u.Id).ToListAsync();
        var orderStats = await _db.Orders
            .Where(o => o.PaymentStatus == "SUCCESS")
            .GroupBy(o => o.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count(), Total = g.Sum(o => o.TotalAmount), LastOrderAt = g.Max(o => o.PlacedAt) })
            .ToDictionaryAsync(x => x.UserId);

        var counts = AllSegments.ToDictionary(s => s, _ => 0);
        foreach (var id in userIds)
        {
            orderStats.TryGetValue(id, out var stats);
            var seg = ComputeSegment(stats?.Count ?? 0, stats?.Total ?? 0, stats?.LastOrderAt);
            counts[seg]++;
        }

        return Ok(AllSegments.Select(s => new CustomerSegmentCountDto(s, counts[s])));
    }

    /// <summary>Full detail for one account, for the admin detail/manage panel.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id)
    {
        var u = await _db.Users.FindAsync(id);
        if (u is null) return NotFound();

        var stats = await _db.Orders.Where(o => o.UserId == id && o.PaymentStatus == "SUCCESS")
            .GroupBy(o => o.UserId)
            .Select(g => new { Count = g.Count(), Total = g.Sum(o => o.TotalAmount), LastOrderAt = g.Max(o => o.PlacedAt) })
            .FirstOrDefaultAsync();

        var segment = ComputeSegment(stats?.Count ?? 0, stats?.Total ?? 0, stats?.LastOrderAt);

        return Ok(new AdminUserDetailDto(u.Id, u.Phone, u.Email, u.FullName, u.Gender, u.PhoneVerified,
            u.EmailVerified, u.CreatedAt, u.Status, u.StatusReason, u.StatusChangedAt, u.StatusChangedBy,
            stats?.Count ?? 0, stats?.Total ?? 0, u.ReferralCode, segment));
    }

    /// <summary>
    /// Sets ACTIVE / DEACTIVATED / BLACKLISTED. Reason is required for the two blocking states so
    /// the "why" is never lost (shown back on this same screen to any admin later), optional when
    /// reactivating. Enforcement happens elsewhere: AuthController.Login refuses to sign a
    /// non-ACTIVE user in, and OrdersController.Checkout refuses a BLACKLISTED user's order even
    /// on an existing, still-valid session.
    /// </summary>
    [HttpPost("{id:guid}/status")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> SetStatus(Guid id, SetUserStatusRequest req)
    {
        if (!ValidStatuses.Contains(req.Status))
            return BadRequest(new { message = "Status must be ACTIVE, DEACTIVATED or BLACKLISTED." });

        if (req.Status != "ACTIVE" && string.IsNullOrWhiteSpace(req.Reason))
            return BadRequest(new { message = "A reason is required to deactivate or blacklist an account." });

        var u = await _db.Users.FindAsync(id);
        if (u is null) return NotFound();

        u.Status = req.Status;
        u.StatusReason = req.Status == "ACTIVE" ? null : req.Reason!.Trim();
        u.StatusChangedAt = DateTime.UtcNow;
        u.StatusChangedBy = User.FindFirstValue(ClaimTypes.Name);
        await _db.SaveChangesAsync();

        return Ok(new { u.Id, u.Status, u.StatusReason, u.StatusChangedAt, u.StatusChangedBy });
    }

    /// <summary>Balance + full ledger for one customer, for the Manage panel on the Users page.</summary>
    [HttpGet("{id:guid}/loyalty")]
    public async Task<IActionResult> LoyaltyLedger(Guid id)
    {
        var userExists = await _db.Users.AnyAsync(u => u.Id == id);
        if (!userExists) return NotFound();

        var transactions = await _db.LoyaltyTransactions.Where(t => t.UserId == id)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new
            {
                t.Id, t.Type, t.Points, t.Description, t.CreatedAt,
                OrderNumber = t.OrderId == null ? null : _db.Orders.Where(o => o.Id == t.OrderId).Select(o => o.OrderNumber).FirstOrDefault()
            })
            .ToListAsync();

        var balance = transactions.Sum(t => t.Points);
        var history = transactions.Select(t => new LoyaltyTransactionDto(t.Id, t.Type, t.Points, t.Description, t.CreatedAt, t.OrderNumber));

        return Ok(new { balance, history });
    }

    /// <summary>Manual credit/debit - a customer-service gesture (goodwill points, correcting a
    /// mistake) rather than anything checkout touches. A debit can't take the balance negative.
    /// </summary>
    [HttpPost("{id:guid}/loyalty/adjust")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> AdjustLoyalty(Guid id, AdminLoyaltyAdjustRequest req)
    {
        if (req.Points == 0) return BadRequest(new { message = "Points must be a non-zero number." });
        if (string.IsNullOrWhiteSpace(req.Reason)) return BadRequest(new { message = "A reason is required." });

        var userExists = await _db.Users.AnyAsync(u => u.Id == id);
        if (!userExists) return NotFound();

        var balance = await _db.LoyaltyTransactions.Where(t => t.UserId == id).SumAsync(t => (int?)t.Points) ?? 0;
        if (balance + req.Points < 0)
            return BadRequest(new { message = $"This would take the balance below zero (current balance: {balance})." });

        var adminName = User.FindFirstValue(ClaimTypes.Name) ?? "admin";
        _db.LoyaltyTransactions.Add(new LoyaltyTransaction
        {
            UserId = id, Type = "ADJUSTED", Points = req.Points,
            Description = $"{req.Reason.Trim()} ({adminName})"
        });
        await _db.SaveChangesAsync();

        return Ok(new { newBalance = balance + req.Points });
    }
}
