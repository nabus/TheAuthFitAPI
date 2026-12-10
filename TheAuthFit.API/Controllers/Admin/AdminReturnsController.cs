using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>Admin queue for reviewing and resolving customer return/refund requests.</summary>
[ApiController]
[Route("api/admin/returns")]
[Authorize(Policy = "AdminOnly")]
public class AdminReturnsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IPaymentService _payments;
    private readonly INotificationService _notifications;
    private readonly IShiprocketService _shiprocket;
    private readonly ILogger<AdminReturnsController> _logger;

    public AdminReturnsController(ApplicationDbContext db, IPaymentService payments,
        INotificationService notifications, IShiprocketService shiprocket, ILogger<AdminReturnsController> logger)
    {
        _db = db; _payments = payments; _notifications = notifications; _shiprocket = shiprocket; _logger = logger;
    }

    /// <summary>Fires the "pickup scheduled" SMS, swallowing any failure so a notification
    /// hiccup never undoes or blocks the pickup action itself (same reasoning as IssueRefund's
    /// own SMS send).</summary>
    private async Task NotifyPickupScheduledAsync(TheAuthFit.API.Models.ReturnRequest returnRequest)
    {
        var order = await _db.Orders.FindAsync(returnRequest.OrderId);
        var buyer = await _db.Users.FindAsync(returnRequest.UserId);
        if (order is null || buyer is null)
        {
            _logger.LogWarning("Pickup notification skipped for return {ReturnId} - order or buyer record is missing.", returnRequest.Id);
            return;
        }

        try
        {
            await _notifications.SendReturnPickupScheduledAsync(returnRequest, order, buyer);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Pickup notification SMS failed for return {ReturnId}", returnRequest.Id);
        }
    }

    /// <summary>
    /// Status is an exact-match dropdown filter. Search matches the order number directly, or
    /// resolves to a set of matching customer ids first (name/phone) and filters by those -
    /// same two-step approach as AdminOrdersController.List, since ReturnRequest also only
    /// has UserId, not a name/phone of its own.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = _db.ReturnRequests
            .Include(r => r.Order).Include(r => r.OrderItem).Include(r => r.Photos)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
            query = query.Where(r => r.Status == status);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            var matchingUserIds = await _db.Users
                .Where(u => (u.FullName != null && u.FullName.ToLower().Contains(term)) || u.Phone.ToLower().Contains(term))
                .Select(u => u.Id).ToListAsync();
            query = query.Where(r => r.Order!.OrderNumber.ToLower().Contains(term) || matchingUserIds.Contains(r.UserId));
        }

        var totalCount = await query.CountAsync();
        var results = await query.OrderByDescending(r => r.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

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
                r.Reason, r.Description, r.Status, r.AdminNotes, r.CreatedAt, r.OrderItem.LineTotal,
                r.RefundId, r.RefundedAmount, r.RefundedAt,
                r.Photos.OrderBy(p => p.SortOrder).Select(p => p.Url).ToList(),
                r.PickupStatus, r.PickupAwbCode, r.PickupCourierName, r.PickupScheduledAt, r.PickupError,
                r.Type, r.ExchangeToSizeSnapshot, r.ExchangeToColorSnapshot, r.ExchangeToVariantId);
        });

        return Ok(new { items = dtos, totalCount, page, pageSize });
    }

    [HttpPatch("{id}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, UpdateReturnStatusRequest req)
    {
        var returnRequest = await _db.ReturnRequests.FindAsync(id);
        if (returnRequest is null) return NotFound();

        var validStatuses = new[] { "PENDING", "APPROVED", "REJECTED", "COMPLETED" };
        if (!validStatuses.Contains(req.Status))
            return BadRequest(new { message = "Invalid status." });

        // An exchange can only reach COMPLETED through CompleteExchange below, which does the
        // actual stock swap - marking it complete here would leave the shopper still owed a
        // size/color swap with nothing recorded against the variants.
        if (req.Status == "COMPLETED" && returnRequest.Type == "EXCHANGE")
            return BadRequest(new { message = "Use the exchange action to complete this request - it swaps the stock between variants." });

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

        // Reverse pickup: the moment a return is approved, auto-schedule a Shiprocket pickup
        // from the shopper's own delivery address - same fire-and-report-the-error pattern as
        // AdminOrdersController's forward-shipment call, so a Shiprocket hiccup never blocks
        // the approval itself (admin can retry via SchedulePickup below). Only fires once
        // (PickupStatus starts NOT_SCHEDULED) - re-saving an already-approved return, or one
        // whose pickup already failed, doesn't silently retry here.
        string? pickupError = null;
        var schedulingNow = req.Status == "APPROVED" && returnRequest.PickupStatus == "NOT_SCHEDULED";
        if (schedulingNow)
        {
            pickupError = await TrySchedulePickupAsync(returnRequest);
        }

        await _db.SaveChangesAsync();

        if (schedulingNow && pickupError is null)
            await NotifyPickupScheduledAsync(returnRequest);

        return Ok(new { pickupError });
    }

    /// <summary>
    /// Retries scheduling the Shiprocket reverse pickup for an already-APPROVED return - either
    /// because the automatic attempt in UpdateStatus failed, or because this return was approved
    /// before pickup tracking existed. No-ops once a pickup has already been scheduled/collected.
    /// </summary>
    [HttpPost("{id}/schedule-pickup")]
    public async Task<IActionResult> SchedulePickup(Guid id)
    {
        var returnRequest = await _db.ReturnRequests.FindAsync(id);
        if (returnRequest is null) return NotFound();

        if (returnRequest.Status != "APPROVED")
            return BadRequest(new { message = "Only an APPROVED return can have its pickup scheduled." });

        if (returnRequest.PickupStatus is "SCHEDULED" or "PICKED_UP")
            return BadRequest(new { message = "A pickup has already been scheduled for this return." });

        var pickupError = await TrySchedulePickupAsync(returnRequest);
        await _db.SaveChangesAsync();

        if (pickupError != null) return BadRequest(new { message = pickupError });

        await NotifyPickupScheduledAsync(returnRequest);
        return Ok(new { returnRequest.PickupStatus, returnRequest.PickupAwbCode, returnRequest.PickupCourierName });
    }

    /// <summary>Admin confirms the courier has actually collected the item - Shiprocket's own
    /// webhook doesn't cover return/reverse shipments the way it does forward ones, so this is
    /// a manual step rather than an automatic status flip.</summary>
    [HttpPost("{id}/mark-picked-up")]
    public async Task<IActionResult> MarkPickedUp(Guid id)
    {
        var returnRequest = await _db.ReturnRequests.FindAsync(id);
        if (returnRequest is null) return NotFound();

        if (returnRequest.PickupStatus != "SCHEDULED")
            return BadRequest(new { message = "Only a SCHEDULED pickup can be marked picked up." });

        returnRequest.PickupStatus = "PICKED_UP";
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Loads the order + buyer + delivery address and attempts the Shiprocket
    /// reverse-pickup call, writing the outcome onto returnRequest either way (caller still
    /// needs to SaveChangesAsync). Returns the error message on failure, or null on success.</summary>
    private async Task<string?> TrySchedulePickupAsync(TheAuthFit.API.Models.ReturnRequest returnRequest)
    {
        var order = await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == returnRequest.OrderId);
        if (order is null)
        {
            returnRequest.PickupStatus = "FAILED";
            returnRequest.PickupError = "Could not schedule pickup: order record is missing.";
            return returnRequest.PickupError;
        }

        var buyer = await _db.Users.FindAsync(returnRequest.UserId);
        var address = await _db.UserAddresses.FindAsync(order.ShippingAddressId);
        if (buyer is null || address is null)
        {
            returnRequest.PickupStatus = "FAILED";
            returnRequest.PickupError = "Could not schedule pickup: buyer or delivery address record is missing.";
            return returnRequest.PickupError;
        }

        try
        {
            var pickup = await _shiprocket.CreateReturnPickupAsync(returnRequest, order, buyer, address);
            returnRequest.PickupShiprocketOrderId = pickup.ShiprocketOrderId;
            returnRequest.PickupAwbCode = pickup.AwbCode;
            returnRequest.PickupCourierName = pickup.CourierName;
            returnRequest.PickupScheduledAt = DateTime.UtcNow;
            returnRequest.PickupStatus = "SCHEDULED";
            returnRequest.PickupError = null;
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Shiprocket return-pickup scheduling failed for return {ReturnId}", returnRequest.Id);
            returnRequest.PickupStatus = "FAILED";
            returnRequest.PickupError = ex.Message;
            return returnRequest.PickupError;
        }
    }

    /// <summary>
    /// Issues a REAL, per-item Razorpay refund (not a status label): calls Razorpay's Refund
    /// API for the exact amount being refunded, and only writes RefundId/RefundedAmount/
    /// RefundedAt - and fires the "AuthFit_Refund_Processed" SMS - once Razorpay has confirmed
    /// the refund. A return can only be refunded once (RefundId being set blocks a second call),
    /// and the amount defaults to the returned item's own line total but can never exceed it,
    /// so admin can refund less (e.g. a partial/restocking case) but never more than that item
    /// was worth.
    /// </summary>
    [HttpPost("{id}/refund")]
    public async Task<IActionResult> IssueRefund(Guid id, IssueRefundRequest req)
    {
        var returnRequest = await _db.ReturnRequests
            .Include(r => r.Order).Include(r => r.OrderItem)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (returnRequest is null) return NotFound();

        if (returnRequest.Status != "APPROVED")
            return BadRequest(new { message = "Only an APPROVED return can be refunded." });

        if (!string.IsNullOrWhiteSpace(returnRequest.RefundId))
            return BadRequest(new { message = $"Already refunded (Razorpay refund {returnRequest.RefundId})." });

        var order = returnRequest.Order;
        var item = returnRequest.OrderItem;
        if (order is null || item is null)
            return BadRequest(new { message = "Order or order item record is missing." });

        if (string.IsNullOrWhiteSpace(order.PaymentRefId))
            return BadRequest(new { message = "No Razorpay payment id on this order - can't refund." });

        var amount = req.Amount ?? item.LineTotal;
        if (amount <= 0) return BadRequest(new { message = "Refund amount must be greater than zero." });
        if (amount > item.LineTotal)
            return BadRequest(new { message = $"Refund amount can't exceed the item's amount (Rs. {item.LineTotal:F2})." });

        string refundId;
        try
        {
            refundId = await _payments.RefundPaymentAsync(order.PaymentRefId, amount,
                $"Return {returnRequest.Id} - order {order.OrderNumber}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Razorpay refund failed for return {ReturnId} / order {OrderNumber}", returnRequest.Id, order.OrderNumber);
            return BadRequest(new { message = $"Razorpay refund failed: {ex.Message}" });
        }

        // Only reached once Razorpay has actually confirmed the refund above.
        returnRequest.RefundId = refundId;
        returnRequest.RefundedAmount = amount;
        returnRequest.RefundedAt = DateTime.UtcNow;
        returnRequest.Status = "COMPLETED";
        returnRequest.ResolvedAt ??= DateTime.UtcNow;

        var referralOrder = await _db.ReferralOrders.FirstOrDefaultAsync(r => r.OrderId == order.Id);
        if (referralOrder != null) referralOrder.Status = "CANCELLED";

        await _db.SaveChangesAsync();

        var buyer = await _db.Users.FindAsync(returnRequest.UserId);
        if (buyer is null)
        {
            _logger.LogWarning("Refund {RefundId} issued for order {OrderNumber} but buyer record is missing - no SMS sent.", refundId, order.OrderNumber);
        }
        else
        {
            await _notifications.SendRefundProcessedAsync(order, buyer, amount);
        }

        return Ok(new { refundId, amount });
    }

    /// <summary>
    /// Resolves an APPROVED exchange request: swaps the order line onto the requested variant
    /// and moves stock between the two variants (no payment involved - price differences, if
    /// any, aren't charged or refunded here, same simplicity trade-off as the rest of the
    /// quantity-discount/preorder work this session). Re-reads the live target variant's stock
    /// rather than trusting the snapshot taken when the shopper first asked, since stock can
    /// move between request and resolution. Mirrors OrdersController's own preorder gate: a
    /// variant with AllowPreorder can still be exchanged into even at zero stock, going negative
    /// the same way a fresh preorder sale would.
    /// </summary>
    [HttpPost("{id}/complete-exchange")]
    public async Task<IActionResult> CompleteExchange(Guid id)
    {
        var returnRequest = await _db.ReturnRequests.Include(r => r.OrderItem)
            .FirstOrDefaultAsync(r => r.Id == id);
        if (returnRequest is null) return NotFound();

        if (returnRequest.Type != "EXCHANGE")
            return BadRequest(new { message = "This request isn't an exchange." });
        if (returnRequest.Status != "APPROVED")
            return BadRequest(new { message = "Only an APPROVED exchange can be completed." });
        if (returnRequest.ExchangeToVariantId is null || returnRequest.OrderItem is null)
            return BadRequest(new { message = "This exchange is missing its target variant or order item." });

        var oldVariant = await _db.ProductVariants.FindAsync(returnRequest.OrderItem.VariantId);
        var newVariant = await _db.ProductVariants
            .Include(v => v.SizeLookup).Include(v => v.ColorLookup)
            .FirstOrDefaultAsync(v => v.Id == returnRequest.ExchangeToVariantId);

        if (oldVariant is null || newVariant is null)
            return BadRequest(new { message = "Original or target variant record is missing." });

        var quantity = returnRequest.OrderItem.Quantity;
        if (newVariant.StockQty < quantity && !newVariant.AllowPreorder)
            return BadRequest(new { message = $"{newVariant.SizeLookup?.Label} / {newVariant.ColorLookup?.Label} doesn't have enough stock for this exchange." });

        newVariant.StockQty -= quantity;
        oldVariant.StockQty += quantity; // restock the item being returned

        returnRequest.OrderItem.VariantId = newVariant.Id;
        returnRequest.OrderItem.SizeSnapshot = newVariant.SizeLookup?.Label;
        returnRequest.OrderItem.ColorSnapshot = newVariant.ColorLookup?.Label;
        returnRequest.OrderItem.IsPreorder = newVariant.StockQty < 0;

        returnRequest.Status = "COMPLETED";
        returnRequest.ResolvedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync();

        return Ok(new { size = newVariant.SizeLookup?.Label, color = newVariant.ColorLookup?.Label });
    }
}
