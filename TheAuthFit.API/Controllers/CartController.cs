using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Cart works pre-login via a session id (a random id the Angular app generates and stores
/// in memory/localStorage-free cookie). No auth required here - login is only enforced at
/// checkout, per the requirement that browsing + adding to cart stays anonymous.
/// </summary>
[ApiController]
[Route("api/cart")]
public class CartController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public CartController(ApplicationDbContext db) => _db = db;

    /// <summary>
    /// Called by the frontend right after a successful login (AuthService.login), so a cart
    /// that started anonymous gets a known owner - without this, AbandonedCartReminderService
    /// has no email/phone to send a reminder to, since CartController never otherwise learns
    /// who the shopper is. Safe to call repeatedly / on an already-linked cart.
    /// </summary>
    [Authorize(Policy = "CustomerOnly")]
    [HttpPost("{sessionId}/link")]
    public async Task<IActionResult> Link(string sessionId)
    {
        var cart = await GetOrCreateCart(sessionId);
        var userId = Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (cart.UserId != userId)
        {
            cart.UserId = userId;
            await _db.SaveChangesAsync();
        }
        return Ok();
    }

    [HttpGet("{sessionId}")]
    public async Task<IActionResult> Get(string sessionId)
    {
        var cart = await GetOrCreateCart(sessionId);
        return Ok(await BuildSummary(cart));
    }

    [HttpPost("{sessionId}/items")]
    public async Task<IActionResult> AddItem(string sessionId, AddCartItemRequest req)
    {
        var cart = await GetOrCreateCart(sessionId);
        var variant = await _db.ProductVariants.FindAsync(req.VariantId);
        if (variant is null) return NotFound("Variant not found.");
        if (variant.StockQty < req.Quantity && !variant.AllowPreorder) return BadRequest("Not enough stock available.");

        var existing = await _db.CartItems.FirstOrDefaultAsync(i => i.CartId == cart.Id && i.VariantId == req.VariantId);
        if (existing != null)
            existing.Quantity += req.Quantity;
        else
            _db.CartItems.Add(new CartItem { CartId = cart.Id, VariantId = req.VariantId, Quantity = req.Quantity });

        cart.UpdatedAt = DateTime.UtcNow;
        cart.ReminderSentAt = null; // contents changed - re-arm the abandoned-cart reminder
        await _db.SaveChangesAsync();
        return Ok(await BuildSummary(cart));
    }

    [HttpPut("{sessionId}/items/{cartItemId}")]
    public async Task<IActionResult> UpdateQty(string sessionId, Guid cartItemId, [FromQuery] int quantity)
    {
        var item = await _db.CartItems.FindAsync(cartItemId);
        if (item is null) return NotFound();
        if (quantity <= 0) _db.CartItems.Remove(item);
        else item.Quantity = quantity;

        var cart = await GetOrCreateCart(sessionId);
        cart.UpdatedAt = DateTime.UtcNow;
        cart.ReminderSentAt = null;
        await _db.SaveChangesAsync();
        return Ok(await BuildSummary(cart));
    }

    [HttpDelete("{sessionId}/items/{cartItemId}")]
    public async Task<IActionResult> RemoveItem(string sessionId, Guid cartItemId)
    {
        var item = await _db.CartItems.FindAsync(cartItemId);
        if (item != null) _db.CartItems.Remove(item);

        var cart = await GetOrCreateCart(sessionId);
        cart.UpdatedAt = DateTime.UtcNow;
        cart.ReminderSentAt = null;
        await _db.SaveChangesAsync();
        return Ok(await BuildSummary(cart));
    }

    private async Task<Cart> GetOrCreateCart(string sessionId)
    {
        var cart = await _db.Carts.FirstOrDefaultAsync(c => c.SessionId == sessionId);
        if (cart is null)
        {
            cart = new Cart { SessionId = sessionId };
            _db.Carts.Add(cart);
            await _db.SaveChangesAsync();
        }
        return cart;
    }

    private async Task<CartSummaryDto> BuildSummary(Cart cart)
    {
        var items = await _db.CartItems.Where(i => i.CartId == cart.Id)
            .Include(i => i.Variant!.Product!.Images)
            .Include(i => i.Variant!.SizeLookup)
            .Include(i => i.Variant!.ColorLookup)
            .Select(i => new CartItemDto(
                i.Id, i.VariantId, i.Variant!.Product!.Slug, i.Variant.Product.Name,
                i.Variant.SizeLookup != null ? i.Variant.SizeLookup.Label : null,
                i.Variant.ColorLookup != null ? i.Variant.ColorLookup.Label : null,
                i.Variant.ColorLookupId,
                i.Variant.Product.Images.Select(im => im.ThumbUrl).FirstOrDefault(),
                i.Variant.PriceOverride ?? i.Variant.Product.DiscountPrice ?? i.Variant.Product.BasePrice,
                i.Quantity, i.Variant.StockQty))
            .ToListAsync();

        return new CartSummaryDto(cart.Id, items, items.Sum(i => i.UnitPrice * i.Quantity));
    }
}
