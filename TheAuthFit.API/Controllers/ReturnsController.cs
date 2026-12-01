using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Customer-facing return/refund requests - covers both genuine faults ("this arrived
/// damaged") and general post-order queries, tied to a specific order line so both the
/// shopper and admin can see exactly which product/size/color it's about. Requires a
/// customer-scoped JWT (only the signed-in shopper's own orders are ever visible here).
/// </summary>
[ApiController]
[Route("api/returns")]
[Authorize(Policy = "CustomerOnly")]
public class ReturnsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public ReturnsController(ApplicationDbContext db) => _db = db;

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    /// <summary>Order lines the signed-in shopper could file a return against.</summary>
    [HttpGet("returnable-items")]
    public async Task<IActionResult> ReturnableItems()
    {
        var userId = CurrentUserId;

        var items = await _db.OrderItems
            .Include(oi => oi.Order)
            .Where(oi => oi.Order!.UserId == userId && oi.Order.PaymentStatus == "SUCCESS")
            .OrderByDescending(oi => oi.Order!.PlacedAt)
            .Select(oi => new
            {
                oi.Id, oi.OrderId, OrderNumber = oi.Order!.OrderNumber, ProductName = oi.ProductNameSnapshot,
                Size = oi.SizeSnapshot, Color = oi.ColorSnapshot, oi.LineTotal, PlacedAt = oi.Order.PlacedAt,
                AlreadyRequested = _db.ReturnRequests.Any(r => r.OrderItemId == oi.Id)
            })
            .ToListAsync();

        var dtos = items.Select(i => new ReturnableOrderItemDto(
            i.Id, i.OrderId, i.OrderNumber, i.ProductName, i.Size, i.Color, i.LineTotal, i.PlacedAt, i.AlreadyRequested));

        return Ok(dtos);
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateReturnRequest req)
    {
        var userId = CurrentUserId;

        var orderItem = await _db.OrderItems.Include(oi => oi.Order)
            .FirstOrDefaultAsync(oi => oi.Id == req.OrderItemId && oi.OrderId == req.OrderId);

        if (orderItem is null || orderItem.Order!.UserId != userId)
            return BadRequest(new { message = "Order item not found for this account." });

        var alreadyExists = await _db.ReturnRequests.AnyAsync(r => r.OrderItemId == req.OrderItemId);
        if (alreadyExists)
            return BadRequest(new { message = "A return request already exists for this item." });

        var validReasons = new[] { "FAULTY", "WRONG_ITEM", "WRONG_SIZE", "NOT_AS_DESCRIBED", "CHANGED_MIND", "OTHER" };
        if (!validReasons.Contains(req.Reason))
            return BadRequest(new { message = "Invalid reason." });

        var returnRequest = new ReturnRequest
        {
            OrderId = req.OrderId,
            OrderItemId = req.OrderItemId,
            UserId = userId,
            Reason = req.Reason,
            Description = req.Description
        };

        _db.ReturnRequests.Add(returnRequest);
        await _db.SaveChangesAsync();

        return Ok(new { returnRequest.Id, message = "Your return request has been submitted." });
    }

    [HttpGet("my")]
    public async Task<IActionResult> My()
    {
        var userId = CurrentUserId;

        var requests = await _db.ReturnRequests
            .Include(r => r.OrderItem)
            .Include(r => r.Order)
            .Where(r => r.UserId == userId)
            .OrderByDescending(r => r.CreatedAt)
            .Select(r => new ReturnRequestDto(
                r.Id, r.Order!.OrderNumber, r.OrderItem!.ProductNameSnapshot,
                r.OrderItem.SizeSnapshot, r.OrderItem.ColorSnapshot,
                r.Reason, r.Description, r.Status, r.CreatedAt))
            .ToListAsync();

        return Ok(requests);
    }
}
