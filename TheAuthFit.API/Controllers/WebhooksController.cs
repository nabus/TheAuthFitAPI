using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Serialization;
using TheAuthFit.API.Data;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Receives Shiprocket's delivery-status callbacks and keeps order.Status / ShippedAt /
/// DeliveredAt in sync automatically as the courier scans the shipment, instead of admin
/// updating them by hand. This is intentionally unauthenticated (Shiprocket's servers call
/// it, not a logged-in user) - instead it's verified by a shared secret token configured
/// in both Shiprocket's webhook settings and appsettings.json (Shiprocket:WebhookToken).
/// </summary>
[ApiController]
[Route("api/webhooks/shiprocket")]
[AllowAnonymous]
public class WebhooksController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _config;
    public WebhooksController(ApplicationDbContext db, IConfiguration config)
    {
        _db = db; _config = config;
    }

    [HttpPost]
    public async Task<IActionResult> ShiprocketStatusUpdate([FromHeader(Name = "X-Webhook-Token")] string? token, [FromBody] JsonElement payload)
    {
        var expectedToken = _config["Shiprocket:WebhookToken"];
        if (string.IsNullOrWhiteSpace(expectedToken) || token != expectedToken)
            return Unauthorized();

        // Shiprocket's payload shape varies a little by event, so this reads defensively
        // rather than binding to one strict DTO. "order_id" here is OUR order number
        // (sent as order_id in the original orders/create/adhoc call) - Shiprocket also
        // has its own internal "sr_order_id" / "channel_order_id", so this is read from
        // whichever field actually carries it back.
        string? ourOrderNumber = ReadString(payload, "order_id") ?? ReadString(payload, "channel_order_id");
        string? currentStatus = ReadString(payload, "current_status") ?? ReadString(payload, "shipment_status");
        string? awbCode = ReadString(payload, "awb") ?? ReadString(payload, "awb_code");
        string? courierName = ReadString(payload, "courier_name");

        if (string.IsNullOrWhiteSpace(ourOrderNumber) || string.IsNullOrWhiteSpace(currentStatus))
            return Ok(); // nothing usable in this payload - ack anyway so Shiprocket doesn't keep retrying

        var order = await _db.Orders.FirstOrDefaultAsync(o => o.OrderNumber == ourOrderNumber);
        if (order is null) return Ok(); // unknown order - ack and move on, nothing to update

        var mappedStatus = MapStatus(currentStatus);
        if (mappedStatus is null) return Ok(); // a status we don't track a transition for (e.g. "AWB ASSIGNED")

        if (!string.IsNullOrWhiteSpace(awbCode)) order.TrackingNumber = awbCode;
        if (!string.IsNullOrWhiteSpace(courierName)) order.CourierName = courierName;

        if (order.Status != mappedStatus && order.Status is not ("CANCELLED" or "RETURNED" or "DELIVERED"))
        {
            order.Status = mappedStatus;
            if (mappedStatus == "SHIPPED") order.ShippedAt ??= DateTime.UtcNow;
            if (mappedStatus == "DELIVERED") order.DeliveredAt ??= DateTime.UtcNow;

            _db.OrderStatusHistories.Add(new Models.OrderStatusHistory
            {
                OrderId = order.Id,
                Status = mappedStatus,
                Note = $"Shiprocket webhook: {currentStatus}"
            });

            // Refer & Earn: same clawback rule as the admin-driven status change - see
            // AdminOrdersController.UpdateStatus and AdminReturnsController.UpdateStatus.
            if (mappedStatus is "CANCELLED" or "RETURNED")
            {
                var referralOrder = await _db.ReferralOrders.FirstOrDefaultAsync(r => r.OrderId == order.Id);
                if (referralOrder != null) referralOrder.Status = "CANCELLED";
            }

            await _db.SaveChangesAsync();
        }

        return Ok();
    }

    /// <summary>Shiprocket's own status strings -> our order pipeline. Anything not listed
    /// here (AWB ASSIGNED, PICKUP SCHEDULED, PICKUP GENERATED, ...) is left alone - those
    /// happen before the order has actually left the warehouse and don't move our status.</summary>
    private static string? MapStatus(string shiprocketStatus)
    {
        var s = shiprocketStatus.Trim().ToUpperInvariant();
        if (s.Contains("DELIVERED") && !s.Contains("RTO")) return "DELIVERED";
        if (s is "PICKED UP" or "SHIPPED" or "IN TRANSIT" or "OUT FOR DELIVERY") return "SHIPPED";
        if (s.Contains("CANCEL")) return "CANCELLED";
        if (s.Contains("RTO") || s.Contains("RETURN")) return "RETURNED";
        return null;
    }

    private static string? ReadString(JsonElement root, string propertyName)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        foreach (var prop in root.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                return prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : prop.Value.ToString();
        }
        return null;
    }
}
