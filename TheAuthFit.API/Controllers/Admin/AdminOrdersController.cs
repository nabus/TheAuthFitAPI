using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers.Admin;

[ApiController]
[Route("api/admin/orders")]
[Authorize(Policy = "AdminOnly")]
public class AdminOrdersController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IShiprocketService _shiprocket;
    private readonly IPaymentService _payments;
    private readonly IConfiguration _config;
    private readonly INotificationService _notifications;
    private readonly IInvoiceService _invoices;
    private readonly ILogger<AdminOrdersController> _logger;
    private readonly IMemoryCache _cache;
    public AdminOrdersController(ApplicationDbContext db, IShiprocketService shiprocket, IPaymentService payments, IConfiguration config,
        INotificationService notifications, IInvoiceService invoices, ILogger<AdminOrdersController> logger, IMemoryCache cache)
    {
        _db = db; _shiprocket = shiprocket; _payments = payments; _config = config;
        _notifications = notifications; _invoices = invoices; _logger = logger; _cache = cache;
    }

    /// <summary>
    /// Status and PaymentStatus are exact-match dropdown filters; DateFrom/DateTo filter on
    /// PlacedAt (DateTo is treated as inclusive of that whole day). Search matches the order
    /// number directly, or - since Order has no name/phone of its own, only UserId - resolves
    /// to a set of matching customer ids first and filters orders by those. userId is an exact
    /// filter to one customer's own orders - used by the "View orders" link on the admin Users
    /// grid (AdminUsersComponent) to show just that one shopper's purchase history, rather than
    /// relying on a name/phone text search that could also match someone else. All optional and
    /// combinable.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] string? paymentStatus,
        [FromQuery] DateTime? dateFrom, [FromQuery] DateTime? dateTo, [FromQuery] string? search,
        [FromQuery] Guid? userId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = _db.Orders.Include(o => o.Items).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(o => o.Status == status);
        if (!string.IsNullOrWhiteSpace(paymentStatus)) query = query.Where(o => o.PaymentStatus == paymentStatus);
        if (dateFrom.HasValue) query = query.Where(o => o.PlacedAt >= dateFrom.Value.Date);
        if (dateTo.HasValue) query = query.Where(o => o.PlacedAt < dateTo.Value.Date.AddDays(1));
        if (userId.HasValue) query = query.Where(o => o.UserId == userId.Value);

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
                o.TotalAmount,
                o.Status,
                o.PaymentStatus,
                o.PlacedAt,
                ItemCount = o.Items.Count,
                o.CourierName,
                o.TrackingNumber,
                o.TrackingUrl,
                o.RefundId,
                o.RefundedAmount,
                o.RefundedAt
            }).ToListAsync();

        // Resolved separately (mirrors AdminReturnsController.List) to keep the orders query
        // above simple, and because it's only ever the current page's worth of customers.
        var userIds = page_.Select(o => o.UserId).Distinct().ToList();
        var users = await _db.Users.Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new { u.FullName, u.Phone });

        var orders = page_.Select(o =>
        {
            users.TryGetValue(o.UserId, out var user);
            return new
            {
                o.Id,
                o.OrderNumber,
                CustomerName = user?.FullName,
                CustomerPhone = user?.Phone,
                o.TotalAmount,
                o.Status,
                o.PaymentStatus,
                o.PlacedAt,
                o.ItemCount,
                o.CourierName,
                o.TrackingNumber,
                o.TrackingUrl,
                o.RefundId,
                o.RefundedAmount,
                o.RefundedAt
            };
        });

        return Ok(new { items = orders, totalCount, page, pageSize });
    }

    /// <summary>Full detail for one order, including its line items with each item's current
    /// ProductId resolved from its VariantId (OrderItem only stores VariantId plus a point-in-time
    /// name/size/color snapshot, not the product itself) - lets the admin UI (the Purchase
    /// History page's expandable order rows) link straight from an order line to that product's
    /// edit page in Products admin.</summary>
    [HttpGet("{id}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var order = await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        var variantIds = order.Items.Select(i => i.VariantId).Distinct().ToList();
        var productIdByVariant = await _db.ProductVariants
            .Where(v => variantIds.Contains(v.Id))
            .ToDictionaryAsync(v => v.Id, v => v.ProductId);

        var items = order.Items.Select(i => new
        {
            i.Id,
            i.VariantId,
            ProductId = productIdByVariant.TryGetValue(i.VariantId, out var pid) ? pid : (Guid?)null,
            i.ProductNameSnapshot,
            i.SizeSnapshot,
            i.ColorSnapshot,
            i.UnitPrice,
            i.Quantity,
            i.LineTotal
        });

        return Ok(new
        {
            order.Id, order.OrderNumber, order.Status, order.PaymentStatus, order.TotalAmount, order.PlacedAt,
            Items = items
        });
    }

    /// <summary>CSV export of every order matching the grid's current filters (not just the
    /// current page) - for pulling into Excel/Sheets for ad-hoc reporting. Capped at 5000 rows
    /// as a sanity limit; the grid's own filters (date range especially) are how an admin would
    /// narrow a bigger result set down anyway.</summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] string? status, [FromQuery] string? paymentStatus,
        [FromQuery] DateTime? dateFrom, [FromQuery] DateTime? dateTo, [FromQuery] string? search)
    {
        var query = _db.Orders.AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(o => o.Status == status);
        if (!string.IsNullOrWhiteSpace(paymentStatus)) query = query.Where(o => o.PaymentStatus == paymentStatus);
        if (dateFrom.HasValue) query = query.Where(o => o.PlacedAt >= dateFrom.Value.Date);
        if (dateTo.HasValue) query = query.Where(o => o.PlacedAt < dateTo.Value.Date.AddDays(1));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            var matchingUserIds = await _db.Users
                .Where(u => (u.FullName != null && u.FullName.ToLower().Contains(term)) || u.Phone.ToLower().Contains(term))
                .Select(u => u.Id).ToListAsync();
            query = query.Where(o => o.OrderNumber.ToLower().Contains(term) || matchingUserIds.Contains(o.UserId));
        }

        var rows = await query.OrderByDescending(o => o.PlacedAt).Take(5000)
            .Select(o => new
            {
                o.OrderNumber, o.UserId, o.Status, o.PaymentStatus, o.TotalAmount, o.PlacedAt,
                o.CourierName, o.TrackingNumber, o.RefundId, o.RefundedAmount
            }).ToListAsync();

        var userIds = rows.Select(r => r.UserId).Distinct().ToList();
        var users = await _db.Users.Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new { u.FullName, u.Phone });

        var csv = new System.Text.StringBuilder();
        csv.AppendLine("Order Number,Customer Name,Customer Phone,Status,Payment Status,Total,Placed At,Courier,Tracking Number,Refund ID,Refunded Amount");
        foreach (var r in rows)
        {
            users.TryGetValue(r.UserId, out var user);
            csv.AppendLine(string.Join(',', new[]
            {
                CsvField(r.OrderNumber), CsvField(user?.FullName), CsvField(user?.Phone),
                CsvField(r.Status), CsvField(r.PaymentStatus), CsvField(r.TotalAmount.ToString("F2")),
                CsvField(r.PlacedAt.ToString("yyyy-MM-dd HH:mm")), CsvField(r.CourierName), CsvField(r.TrackingNumber),
                CsvField(r.RefundId), CsvField(r.RefundedAmount?.ToString("F2"))
            }));
        }

        var bytes = System.Text.Encoding.UTF8.GetBytes(csv.ToString());
        return File(bytes, "text/csv", $"orders-export-{DateTime.UtcNow:yyyyMMdd-HHmm}.csv");
    }

    private static string CsvField(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Contains(',') || value.Contains('"') || value.Contains('\n')
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
    }

    private static readonly string[] BulkAllowedStatuses = { "PACKED", "SHIPPED", "DELIVERED", "CANCELLED" };

    /// <summary>Bulk status change for the Orders grid's row-checkbox selection. Deliberately
    /// narrower than the single-order UpdateStatus above: no Shiprocket shipment creation (bulk
    /// "mark as Packed" has no per-order courier decision to make), and restricted to the
    /// statuses that make sense to apply identically across many orders at once. SMS
    /// notifications still fire per order, same as a single update, so customers aren't left
    /// uninformed just because the admin used the bulk action.</summary>
    [Authorize(Policy = "AdminManage")]
    [HttpPost("bulk-status")]
    public async Task<IActionResult> BulkUpdateStatus(BulkOrderStatusRequest req)
    {
        if (!BulkAllowedStatuses.Contains(req.Status))
            return BadRequest(new { message = "Bulk update only supports Packed, Shipped, Delivered, or Cancelled." });
        if (req.OrderIds.Count == 0) return BadRequest(new { message = "No orders selected." });
        if (req.OrderIds.Count > 200) return BadRequest(new { message = "Select 200 orders or fewer at a time." });

        var orders = await _db.Orders.Where(o => req.OrderIds.Contains(o.Id)).ToListAsync();
        var buyerIds = orders.Select(o => o.UserId).Distinct().ToList();
        var buyers = await _db.Users.Where(u => buyerIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u);

        var updated = 0;
        foreach (var order in orders)
        {
            if (order.Status == req.Status) continue;
            order.Status = req.Status;
            if (req.Status == "SHIPPED") order.ShippedAt ??= DateTime.UtcNow;
            if (req.Status == "DELIVERED") order.DeliveredAt ??= DateTime.UtcNow;
            _db.OrderStatusHistories.Add(new OrderStatusHistory
            {
                OrderId = order.Id,
                Status = req.Status,
                Note = string.IsNullOrWhiteSpace(req.Note) ? "Bulk update" : req.Note.Trim()
            });

            if (req.Status is "CANCELLED")
            {
                var referralOrder = await _db.ReferralOrders.FirstOrDefaultAsync(r => r.OrderId == order.Id);
                if (referralOrder != null) referralOrder.Status = "CANCELLED";
            }

            if (buyers.TryGetValue(order.UserId, out var buyer))
            {
                if (req.Status == "SHIPPED") await _notifications.SendOrderShippedAsync(order, buyer);
                else if (req.Status == "DELIVERED") await _notifications.SendOrderDeliveredAsync(order, buyer);
                else if (req.Status == "CANCELLED") await _notifications.SendOrderCancelledAsync(order, buyer);
            }
            updated++;
        }

        if (updated > 0) _cache.Remove(ProductAggregateCacheKeys.BestsellerIds);
        await _db.SaveChangesAsync();
        return Ok(new { updated, skipped = orders.Count - updated });
    }

    /// <summary>GST tax invoice PDF for any order - unlike the customer-facing version, no
    /// payment-status gate, since admin may need a copy regardless (e.g. to resend one, or to
    /// check an older order) and no UserId scoping since admin can access any order.</summary>
    [HttpGet("{id}/invoice")]
    public async Task<IActionResult> Invoice(Guid id)
    {
        var order = await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        var user = await _db.Users.FindAsync(order.UserId);
        var address = await _db.UserAddresses.FindAsync(order.ShippingAddressId);
        var pdf = _invoices.GenerateInvoice(order, user!, address);
        return File(pdf, "application/pdf", $"Invoice-{order.OrderNumber}.pdf");
    }

    private static readonly string[] AllowedStatuses =
        { "PENDING_PAYMENT", "PAID", "PACKED", "SHIPPED", "DELIVERED", "CANCELLED", "RETURNED" };

    /// <summary>
    /// Move an order through PACKED -> SHIPPED -> DELIVERED (or CANCELLED / RETURNED) and
    /// optionally attach courier + tracking details. Every status change is recorded in
    /// order_status_history, which is what the customer's tracking timeline displays.
    /// </summary>
    [HttpPatch("{id}/status")]
    public async Task<IActionResult> UpdateStatus(Guid id, UpdateOrderStatusRequest req)
    {
        if (!AllowedStatuses.Contains(req.Status)) return BadRequest("Unknown status.");

        var order = await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        if (!string.IsNullOrWhiteSpace(req.CourierName)) order.CourierName = req.CourierName.Trim();
        if (!string.IsNullOrWhiteSpace(req.TrackingNumber)) order.TrackingNumber = req.TrackingNumber.Trim();
        if (!string.IsNullOrWhiteSpace(req.TrackingUrl)) order.TrackingUrl = req.TrackingUrl.Trim();

        string? shiprocketError = null;

        if (order.Status != req.Status)
        {
            order.Status = req.Status;
            if (req.Status == "SHIPPED") order.ShippedAt ??= DateTime.UtcNow;
            if (req.Status == "DELIVERED") order.DeliveredAt ??= DateTime.UtcNow;
            _db.OrderStatusHistories.Add(new OrderStatusHistory
            {
                OrderId = order.Id,
                Status = req.Status,
                Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim()
            });

            // Refer & Earn: a cancelled/returned order never pays out. If a commission on it
            // was already marked Paid, this still flips it to CANCELLED (PaidAt is left as-is)
            // so the admin Referrals screen flags it as needing clawback rather than losing
            // track of it silently.
            if (req.Status is "CANCELLED" or "RETURNED")
            {
                var referralOrder = await _db.ReferralOrders.FirstOrDefaultAsync(r => r.OrderId == order.Id);
                if (referralOrder != null) referralOrder.Status = "CANCELLED";
            }

            // Shiprocket: the moment an order is marked Packed, hand it off to Shiprocket to
            // create the shipment, assign a courier + AWB, and schedule pickup - so admin never
            // has to go create it by hand in the Shiprocket dashboard. If this call fails (API
            // hiccup, missing config, no serviceable courier), the status change itself still
            // goes through; the failure is just reported back so admin can create it manually
            // in Shiprocket and paste the AWB/courier into this same screen as a fallback.
            if (req.Status == "PACKED" && string.IsNullOrWhiteSpace(order.ShiprocketShipmentId))
            {
                var buyer = await _db.Users.FindAsync(order.UserId);
                var address = await _db.UserAddresses.FindAsync(order.ShippingAddressId);
                if (buyer is null || address is null)
                {
                    shiprocketError = "Could not create the Shiprocket shipment: buyer or address record is missing.";
                }
                else
                {
                    try
                    {
                        var shipment = await _shiprocket.CreateShipmentAsync(order, buyer, address);
                        order.ShiprocketOrderId = shipment.ShiprocketOrderId;
                        order.ShiprocketShipmentId = shipment.ShiprocketShipmentId;
                        if (!string.IsNullOrWhiteSpace(shipment.AwbCode)) order.TrackingNumber = shipment.AwbCode;
                        if (!string.IsNullOrWhiteSpace(shipment.CourierName)) order.CourierName = shipment.CourierName;
                        if (!string.IsNullOrWhiteSpace(shipment.TrackingUrl)) order.TrackingUrl = shipment.TrackingUrl;

                        if (_config.GetValue<bool>("Shiprocket:TestMode"))
                            shiprocketError = "Order marked Packed. Shiprocket:TestMode is on, so no real shipment was created (fake tracking fields saved instead).";
                    }
                    catch (Exception ex)
                    {
                        shiprocketError = $"Order marked Packed, but Shiprocket shipment creation failed: {ex.Message}";
                    }
                }
            }

            // Shipped/Delivered/Cancelled SMS: fire-and-forget-ish, but awaited so failures
            // land in notification_log rather than racing the response. NotificationService
            // already swallows SMS failures internally (logs FAILED, doesn't throw), so a
            // missing DLT template or MSG91 hiccup here can't block the status change itself -
            // same fallback philosophy as the Shiprocket call above. RETURNED has no matching
            // DLT template registered yet (AuthFit_Refund_Processed / AuthFit_Return_Pickup
            // don't map cleanly to a single status), so it's deliberately left out here.
            if (req.Status is "SHIPPED" or "DELIVERED" or "CANCELLED")
            {
                var buyer = await _db.Users.FindAsync(order.UserId);
                if (buyer is null)
                {
                    _logger.LogWarning("Order {OrderNumber} marked {Status} but buyer record is missing - no SMS sent.", order.OrderNumber, req.Status);
                }
                else if (req.Status == "SHIPPED")
                {
                    await _notifications.SendOrderShippedAsync(order, buyer);
                }
                else if (req.Status == "DELIVERED")
                {
                    await _notifications.SendOrderDeliveredAsync(order, buyer);
                }
                else
                {
                    await _notifications.SendOrderCancelledAsync(order, buyer);
                }
            }

            // A status change can move a product in or out of the units-sold count behind the
            // bestseller badge (e.g. PAID -> DELIVERED keeps counting it, PAID -> CANCELLED
            // stops counting it) - evict so the next product-list request recomputes rather
            // than serving a stale ranking for up to the cache's TTL.
            _cache.Remove(ProductAggregateCacheKeys.BestsellerIds);
        }

        await _db.SaveChangesAsync();
        return shiprocketError is null ? NoContent() : Ok(new { message = shiprocketError });
    }

    /// <summary>
    /// Issues a REAL Razorpay refund for a cancelled or returned, already-paid order - the
    /// counterpart to AdminReturnsController.IssueRefund, but for the whole order rather than
    /// one returned item. RETURNED is included alongside CANCELLED because it means the same
    /// thing from a "does this shopper get their money back" standpoint - an RTO'd prepaid
    /// order (see the "Returned" option's own explanation in UpdateStatus) never reached the
    /// customer either, so it needs the exact same refund path, not a separate one. Only
    /// reachable once the order is in one of those two statuses (set via UpdateStatus above),
    /// and only once: RefundId being non-null on the order blocks a second refund. Defaults to
    /// the order's full TotalAmount but admin can refund less (e.g. a restocking fee deducted),
    /// never more than that.
    /// </summary>
    [HttpPost("{id}/refund")]
    public async Task<IActionResult> IssueRefund(Guid id, IssueRefundRequest req)
    {
        var order = await _db.Orders.FirstOrDefaultAsync(o => o.Id == id);
        if (order is null) return NotFound();

        if (order.Status != "CANCELLED" && order.Status != "RETURNED")
            return BadRequest(new { message = "Only a CANCELLED or RETURNED order can be refunded here." });

        if (!string.IsNullOrWhiteSpace(order.RefundId))
            return BadRequest(new { message = $"Already refunded (Razorpay refund {order.RefundId})." });

        if (string.IsNullOrWhiteSpace(order.PaymentRefId))
            return BadRequest(new { message = "No Razorpay payment id on this order - can't refund." });

        var amount = req.Amount ?? order.TotalAmount;
        if (amount <= 0) return BadRequest(new { message = "Refund amount must be greater than zero." });
        if (amount > order.TotalAmount)
            return BadRequest(new { message = $"Refund amount can't exceed the order total (Rs. {order.TotalAmount:F2})." });

        string refundId;
        try
        {
            refundId = await _payments.RefundPaymentAsync(order.PaymentRefId, amount,
                $"Cancelled order {order.OrderNumber}");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Razorpay refund failed for cancelled order {OrderNumber}", order.OrderNumber);
            return BadRequest(new { message = $"Razorpay refund failed: {ex.Message}" });
        }

        // Only reached once Razorpay has actually confirmed the refund above.
        order.RefundId = refundId;
        order.RefundedAmount = amount;
        order.RefundedAt = DateTime.UtcNow;
        order.PaymentStatus = "REFUNDED";

        await _db.SaveChangesAsync();

        var buyer = await _db.Users.FindAsync(order.UserId);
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
}