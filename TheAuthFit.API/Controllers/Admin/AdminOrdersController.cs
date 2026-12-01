using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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
    public AdminOrdersController(ApplicationDbContext db, IShiprocketService shiprocket)
    {
        _db = db; _shiprocket = shiprocket;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = _db.Orders.Include(o => o.Items).AsQueryable();
        if (!string.IsNullOrWhiteSpace(status)) query = query.Where(o => o.Status == status);

        var orders = await query.OrderByDescending(o => o.PlacedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(o => new
            {
                o.Id,
                o.OrderNumber,
                o.TotalAmount,
                o.Status,
                o.PaymentStatus,
                o.PlacedAt,
                ItemCount = o.Items.Count,
                o.CourierName,
                o.TrackingNumber,
                o.TrackingUrl
            }).ToListAsync();

        return Ok(orders);
    }

    [HttpGet("{id}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var order = await _db.Orders.Include(o => o.Items).FirstOrDefaultAsync(o => o.Id == id);
        return order is null ? NotFound() : Ok(order);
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
                    }
                    catch (Exception ex)
                    {
                        shiprocketError = $"Order marked Packed, but Shiprocket shipment creation failed: {ex.Message}";
                    }
                }
            }
        }

        await _db.SaveChangesAsync();
        return shiprocketError is null ? NoContent() : Ok(new { message = shiprocketError });
    }
}