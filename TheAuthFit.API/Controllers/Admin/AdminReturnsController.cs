using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>Admin queue for reviewing and resolving customer return/refund requests.</summary>
[ApiController]
[Route("api/admin/returns")]
[Authorize(Policy = "AdminOnly")]
public class AdminReturnsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public AdminReturnsController(ApplicationDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status)
    {
        var query = _db.ReturnRequests
            .Include(r => r.Order).Include(r => r.OrderItem)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(r => r.Status == status);

        var results = await query.OrderByDescending(r => r.CreatedAt).ToListAsync();

        // Customer name/phone pulled separately to keep the query above simple.
        var userIds = results.Select(r => r.UserId).Distinct().ToList();
        var users = await _db.Users.Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new { u.FullName, u.Phone });

        var dtos = results.Select(r =>
        {
            users.TryGetValue(r.UserId, out var user);
            return new AdminReturnRequestDto(
                r.Id, r.Order!.OrderNumber, user?.FullName ?? "Unknown", user?.Phone ?? "-",
                r.OrderItem!.ProductNameSnapshot, r.OrderItem.SizeSnapshot, r.OrderItem.ColorSnapshot,
                r.Reason, r.Description, r.Status, r.AdminNotes, r.CreatedAt);
        });

        return Ok(dtos);
    }

    [HttpPatch("{id}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, UpdateReturnStatusRequest req)
    {
        var returnRequest = await _db.ReturnRequests.FindAsync(id);
        if (returnRequest is null) return NotFound();

        var validStatuses = new[] { "PENDING", "APPROVED", "REJECTED", "COMPLETED" };
        if (!validStatuses.Contains(req.Status))
            return BadRequest(new { message = "Invalid status." });

        returnRequest.Status = req.Status;
        if (!string.IsNullOrWhiteSpace(req.AdminNotes)) returnRequest.AdminNotes = req.AdminNotes;
        if (req.Status is "APPROVED" or "REJECTED" or "COMPLETED") returnRequest.ResolvedAt = DateTime.UtcNow;

        // Refer & Earn: an accepted return cancels any commission earned on that order (a
        // rejected return leaves it untouched). If it was already paid, this still flips it to
        // CANCELLED so the admin Referrals screen flags it for clawback.
        if (req.Status is "APPROVED" or "COMPLETED")
        {
            var referralOrder = await _db.ReferralOrders.FirstOrDefaultAsync(r => r.OrderId == returnRequest.OrderId);
            if (referralOrder != null) referralOrder.Status = "CANCELLED";
        }

        await _db.SaveChangesAsync();
        return NoContent();
    }
}
