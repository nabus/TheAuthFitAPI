using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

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

    /// <summary>Paged list, newest signup first. status is an exact-match filter; search matches
    /// name, phone or email; dateFrom/dateTo filter by signup date (CreatedAt).</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? search,
        [FromQuery] DateTime? dateFrom, [FromQuery] DateTime? dateTo,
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

        var totalCount = await query.CountAsync();

        var users = await query.OrderByDescending(u => u.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(u => new
            {
                u.Id, u.Phone, u.Email, u.FullName, u.PhoneVerified, u.EmailVerified, u.CreatedAt,
                u.Status, u.StatusReason, u.StatusChangedAt, u.StatusChangedBy
            })
            .ToListAsync();

        // One grouped query for order counts/spend rather than one query per user in the page.
        var userIds = users.Select(u => u.Id).ToList();
        var orderStats = await _db.Orders
            .Where(o => userIds.Contains(o.UserId) && o.PaymentStatus == "SUCCESS")
            .GroupBy(o => o.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count(), Total = g.Sum(o => o.TotalAmount) })
            .ToDictionaryAsync(x => x.UserId);

        var items = users.Select(u =>
        {
            orderStats.TryGetValue(u.Id, out var stats);
            return new AdminUserListItemDto(u.Id, u.Phone, u.Email, u.FullName, u.PhoneVerified, u.EmailVerified,
                u.CreatedAt, u.Status, u.StatusReason, u.StatusChangedAt, u.StatusChangedBy,
                stats?.Count ?? 0, stats?.Total ?? 0);
        });

        return Ok(new { items, totalCount, page, pageSize });
    }

    /// <summary>Full detail for one account, for the admin detail/manage panel.</summary>
    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id)
    {
        var u = await _db.Users.FindAsync(id);
        if (u is null) return NotFound();

        var stats = await _db.Orders.Where(o => o.UserId == id && o.PaymentStatus == "SUCCESS")
            .GroupBy(o => o.UserId)
            .Select(g => new { Count = g.Count(), Total = g.Sum(o => o.TotalAmount) })
            .FirstOrDefaultAsync();

        return Ok(new AdminUserDetailDto(u.Id, u.Phone, u.Email, u.FullName, u.Gender, u.PhoneVerified,
            u.EmailVerified, u.CreatedAt, u.Status, u.StatusReason, u.StatusChangedAt, u.StatusChangedBy,
            stats?.Count ?? 0, stats?.Total ?? 0, u.ReferralCode));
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
}
