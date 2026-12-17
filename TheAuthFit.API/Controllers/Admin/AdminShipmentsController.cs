using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Read-mostly admin view of Shiprocket's own forward-shipment statuses - distinct from the
/// order-management actions in AdminOrdersController (status changes, refunds, etc.), this is
/// specifically about seeing where a shipment currently stands with the courier. The reverse-
/// pickup side (returns/exchanges being collected back) already has its own view on the Admin
/// Returns page; this controller only covers the outbound side. The one write path here
/// (Refresh) only ever pulls a live status from Shiprocket and applies it exactly like the
/// webhook would (same ShiprocketService.MapOrderPipelineStatus mapping) - never a status
/// admin picks by hand, that's still AdminOrdersController.UpdateStatus's job.
/// </summary>
[ApiController]
[Route("api/admin/shipments")]
[Authorize(Policy = "AdminOnly")]
public class AdminShipmentsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IShiprocketService _shiprocket;
    private readonly ILogger<AdminShipmentsController> _logger;

    public AdminShipmentsController(ApplicationDbContext db, IShiprocketService shiprocket, ILogger<AdminShipmentsController> logger)
    {
        _db = db; _shiprocket = shiprocket; _logger = logger;
    }

    /// <summary>
    /// Lists every order that has reached Shiprocket at least once (has a ShiprocketOrderId) -
    /// an order still PENDING_PAYMENT/PAID has no shipment yet, so it has nothing to show here
    /// and would just be noise. "status" filters on our own coarse Order.Status; "courier" and
    /// "search" (order number or customer name/phone) narrow further - same two-step customer
    /// lookup as AdminOrdersController.List, since Order only has UserId, not a name/phone of
    /// its own.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? courier,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = _db.Orders.Where(o => o.ShiprocketOrderId != null).AsQueryable();

        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(o => o.Status == status);
        if (!string.IsNullOrWhiteSpace(courier)) query = query.Where(o => o.CourierName == courier);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            var matchingUserIds = await _db.Users
                .Where(u => (u.FullName != null && u.FullName.ToLower().Contains(term)) || u.Phone.ToLower().Contains(term))
                .Select(u => u.Id).ToListAsync();
            query = query.Where(o => o.OrderNumber.ToLower().Contains(term) || matchingUserIds.Contains(o.UserId));
        }

        var totalCount = await query.CountAsync();

        var page_ = await query.OrderByDescending(o => o.PlacedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new
            {
                o.Id,
                o.OrderNumber,
                o.UserId,
                o.Status,
                o.ShiprocketStatus,
                o.ShiprocketStatusUpdatedAt,
                o.ShiprocketOrderId,
                o.ShiprocketShipmentId,
                o.CourierName,
                o.TrackingNumber,
                o.TrackingUrl,
                o.PlacedAt,
                o.ShippedAt,
                o.DeliveredAt
            }).ToListAsync();

        // Resolved separately (mirrors AdminOrdersController.List / AdminReturnsController.List)
        // to keep the orders query above simple, and because it's only ever the current page's
        // worth of customers.
        var userIds = page_.Select(o => o.UserId).Distinct().ToList();
        var users = await _db.Users.Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new { u.FullName, u.Phone });

        var items = page_.Select(o =>
        {
            users.TryGetValue(o.UserId, out var user);
            return new AdminShipmentDto(o.Id, o.OrderNumber, user?.FullName ?? "Unknown", user?.Phone ?? "-",
                o.Status, o.ShiprocketStatus, o.ShiprocketStatusUpdatedAt, o.ShiprocketOrderId, o.ShiprocketShipmentId,
                o.CourierName, o.TrackingNumber, o.TrackingUrl, o.PlacedAt, o.ShippedAt, o.DeliveredAt);
        });

        return Ok(new { items, totalCount, page, pageSize });
    }

    /// <summary>Distinct courier names currently in use, for the filter dropdown - cheap enough
    /// to compute on every page load rather than cached, since the orders table is small and
    /// couriers only change a handful of times a day at most.</summary>
    [HttpGet("couriers")]
    public async Task<IActionResult> Couriers()
    {
        var couriers = await _db.Orders.Where(o => o.CourierName != null)
            .Select(o => o.CourierName!).Distinct().OrderBy(c => c).ToListAsync();
        return Ok(couriers);
    }

    /// <summary>Full detail for one shipment, including its status-history timeline - already
    /// recorded in OrderStatusHistory for every coarse-status transition (admin-driven, webhook-
    /// driven, or from a manual refresh below), just not previously surfaced anywhere.</summary>
    [HttpGet("{id}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var order = await _db.Orders.FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        var history = await _db.OrderStatusHistories.Where(h => h.OrderId == id)
            .OrderBy(h => h.CreatedAt)
            .Select(h => new AdminShipmentStatusHistoryEntryDto(h.Status, h.Note, h.CreatedAt))
            .ToListAsync();

        return Ok(new AdminShipmentDetailDto(order.Id, order.OrderNumber, order.Status, order.ShiprocketStatus,
            order.ShiprocketStatusUpdatedAt, order.ShiprocketOrderId, order.ShiprocketShipmentId,
            order.CourierName, order.TrackingNumber, order.TrackingUrl, history));
    }

    /// <summary>
    /// Pulls Shiprocket's current live status for this order's AWB and applies it exactly the
    /// way the webhook would (same ShiprocketService.MapOrderPipelineStatus mapping, same
    /// terminal-state guard, same history/referral-clawback handling) - a manual fallback for
    /// whenever the webhook might have missed an event, not a separate code path that could
    /// ever disagree with it. Also returns Shiprocket's full raw activity log for this lookup
    /// (not persisted - just shown as the refresh result), since the admin page is the one
    /// place that timeline is actually useful.
    /// </summary>
    [HttpPost("{id}/refresh")]
    public async Task<IActionResult> Refresh(Guid id)
    {
        var order = await _db.Orders.FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        if (string.IsNullOrWhiteSpace(order.TrackingNumber))
            return BadRequest(new { message = "This order has no AWB/tracking number yet - nothing to look up on Shiprocket." });

        ShiprocketTrackingResult tracking;
        try
        {
            tracking = await _shiprocket.TrackShipmentAsync(order.TrackingNumber);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Shiprocket tracking refresh failed for order {OrderNumber}", order.OrderNumber);
            return BadRequest(new { message = $"Shiprocket tracking lookup failed: {ex.Message}" });
        }

        if (!string.IsNullOrWhiteSpace(tracking.CourierName)) order.CourierName = tracking.CourierName;

        if (!string.IsNullOrWhiteSpace(tracking.CurrentStatus))
        {
            order.ShiprocketStatus = tracking.CurrentStatus;
            order.ShiprocketStatusUpdatedAt = DateTime.UtcNow;

            // Shared with WebhooksController so a manual refresh can never disagree with what
            // the webhook itself would have done for the same raw status.
            var mappedStatus = ShiprocketService.MapOrderPipelineStatus(tracking.CurrentStatus);
            if (mappedStatus != null && order.Status != mappedStatus && order.Status is not ("CANCELLED" or "RETURNED" or "DELIVERED"))
            {
                order.Status = mappedStatus;
                if (mappedStatus == "SHIPPED") order.ShippedAt ??= DateTime.UtcNow;
                if (mappedStatus == "DELIVERED") order.DeliveredAt ??= DateTime.UtcNow;

                _db.OrderStatusHistories.Add(new OrderStatusHistory
                {
                    OrderId = order.Id,
                    Status = mappedStatus,
                    Note = $"Manual refresh: {tracking.CurrentStatus}"
                });

                // Refer & Earn: same clawback rule as the webhook / admin-driven status change -
                // see WebhooksController, AdminOrdersController.UpdateStatus, AdminReturnsController.UpdateStatus.
                if (mappedStatus is "CANCELLED" or "RETURNED")
                {
                    var referralOrder = await _db.ReferralOrders.FirstOrDefaultAsync(r => r.OrderId == order.Id);
                    if (referralOrder != null) referralOrder.Status = "CANCELLED";
                }
            }
        }

        await _db.SaveChangesAsync();

        var activities = tracking.Activities
            .Select(a => new AdminShipmentTrackingActivityDto(a.Date, a.Status, a.Location))
            .ToList();

        return Ok(new AdminShipmentRefreshResultDto(order.ShiprocketStatus, order.Status, activities));
    }
}
