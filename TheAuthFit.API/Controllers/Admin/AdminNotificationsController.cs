using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Backs the notification bell in the admin top bar. Combines a few different kinds of "things
/// an admin should look at" into one summary so the bar can poll a single endpoint:
///   - NewErrorCount: app_error_logs rows logged after sinceErrors (defaults to last 24h if the
///     admin's browser hasn't seen any yet) - see AdminLogsController / Logging/DatabaseLoggerProvider.
///   - LowStockCount: active variants at or below their reorder level - same query as
///     AdminInventoryController.LowStock's "items", just a count.
///   - PendingReturnsCount: return requests still awaiting a decision.
///   - PendingRefundsCount: cancelled orders, and approved returns, that haven't had a refund
///     issued yet - these are easy to lose track of since nothing else surfaces them.
///   - PayoutsReadyCount: referral commissions past the delivery + grace-period window (see
///     AdminReferralsController.GraceDays) that haven't been paid out yet.
/// </summary>
[ApiController]
[Route("api/admin/notifications")]
[Authorize(Policy = "AdminOnly")]
public class AdminNotificationsController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public AdminNotificationsController(ApplicationDbContext db)
    {
        _db = db;
    }

    // Mirrors AdminReferralsController.GraceDays - how long after delivery a referral
    // commission sits before it's eligible for payout.
    private const int ReferralGraceDays = 7;

    [HttpGet("summary")]
    public async Task<IActionResult> Summary([FromQuery] DateTime? sinceErrors)
    {
        var errorsSince = sinceErrors ?? DateTime.UtcNow.AddHours(-24);

        var newErrorCount = await _db.AppErrorLogs.CountAsync(l => l.OccurredAt > errorsSince);

        var lowStockCount = await _db.ProductVariants.CountAsync(v => v.IsActive && v.StockQty <= v.ReorderLevel);

        var pendingReturnsCount = await _db.ReturnRequests.CountAsync(r => r.Status == "PENDING");

        var approvedReturnsAwaitingRefund = await _db.ReturnRequests
            .CountAsync(r => r.Status == "APPROVED" && r.RefundId == null);
        var cancelledOrdersAwaitingRefund = await _db.Orders
            .CountAsync(o => o.Status == "CANCELLED" && o.RefundId == null && o.PaymentStatus == "PAID");
        var pendingRefundsCount = approvedReturnsAwaitingRefund + cancelledOrdersAwaitingRefund;

        var now = DateTime.UtcNow;
        var payoutsReadyCount = await _db.ReferralOrders
            .Where(ro => ro.Status == "PENDING" && ro.PaidAt == null)
            .Join(_db.Orders, ro => ro.OrderId, o => o.Id, (ro, o) => o.DeliveredAt)
            .CountAsync(deliveredAt => deliveredAt != null && deliveredAt.Value.AddDays(ReferralGraceDays) <= now);

        return Ok(new AdminNotificationSummaryDto(newErrorCount, lowStockCount, pendingReturnsCount,
            pendingRefundsCount, payoutsReadyCount));
    }
}
