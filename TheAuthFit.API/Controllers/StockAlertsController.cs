using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// "Notify me when back in stock" subscriptions for a sold-out size/color. Actual sending
/// happens in NotificationService.NotifyBackInStockAsync, triggered from
/// AdminInventoryController.Adjust / AdminProductsController.Update the moment a variant's
/// stock crosses from zero back up to positive - nothing here sends anything itself.
/// </summary>
[ApiController]
[Route("api/stock-alerts")]
[Authorize(Policy = "CustomerOnly")]
public class StockAlertsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public StockAlertsController(ApplicationDbContext db) => _db = db;

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpPost]
    public async Task<IActionResult> Subscribe(SubscribeStockAlertRequest req)
    {
        var variant = await _db.ProductVariants.FindAsync(req.VariantId);
        if (variant is null) return NotFound();

        var existing = await _db.StockAlerts.FirstOrDefaultAsync(a => a.UserId == CurrentUserId && a.VariantId == req.VariantId);
        if (existing is null)
        {
            _db.StockAlerts.Add(new StockAlert { UserId = CurrentUserId, VariantId = req.VariantId });
        }
        else if (variant.StockQty <= 0)
        {
            // Already subscribed, still out of stock, and asking again (e.g. they revisited
            // the page) - re-arm in case an earlier restock+notify cycle already happened and
            // it sold out again, so a fresh restock still reaches them.
            existing.NotifiedAt = null;
        }
        await _db.SaveChangesAsync();
        return Ok();
    }

    /// <summary>Whether the current user is already subscribed for this variant - lets the
    /// product page show "We'll notify you" instead of the button once they've already asked.</summary>
    [HttpGet("{variantId:guid}")]
    public async Task<IActionResult> IsSubscribed(Guid variantId)
    {
        var subscribed = await _db.StockAlerts.AnyAsync(a => a.UserId == CurrentUserId && a.VariantId == variantId);
        return Ok(new { subscribed });
    }

    /// <summary>
    /// "Notify me" for a size/color combination that has no variant row at all yet (as opposed
    /// to Subscribe above, which requires one to already exist). Sent once when a matching
    /// variant is actually added - see NotificationService.NotifyVariantAvailableAsync, called
    /// from AdminProductsController.Update.
    /// </summary>
    [HttpPost("variant-availability")]
    public async Task<IActionResult> SubscribeVariantAvailability(SubscribeVariantAvailabilityRequest req)
    {
        var product = await _db.Products.FindAsync(req.ProductId);
        if (product is null) return NotFound();

        var existing = await _db.VariantAvailabilityAlerts.FirstOrDefaultAsync(a =>
            a.UserId == CurrentUserId && a.ProductId == req.ProductId && a.Size == req.Size && a.ColorLookupId == req.ColorLookupId);
        if (existing is null)
        {
            _db.VariantAvailabilityAlerts.Add(new VariantAvailabilityAlert
            {
                UserId = CurrentUserId, ProductId = req.ProductId, Size = req.Size, ColorLookupId = req.ColorLookupId
            });
        }
        else
        {
            existing.NotifiedAt = null; // re-arm, same reasoning as Subscribe above
        }
        await _db.SaveChangesAsync();
        return Ok();
    }

    /// <summary>Whether the current user already asked for this exact size/color combination -
    /// same "We'll notify you" UI purpose as IsSubscribed above.</summary>
    [HttpGet("variant-availability")]
    public async Task<IActionResult> IsSubscribedToVariantAvailability(
        [FromQuery] Guid productId, [FromQuery] string size, [FromQuery] int? colorLookupId)
    {
        var subscribed = await _db.VariantAvailabilityAlerts.AnyAsync(a =>
            a.UserId == CurrentUserId && a.ProductId == productId && a.Size == size && a.ColorLookupId == colorLookupId);
        return Ok(new { subscribed });
    }
}
