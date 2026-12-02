using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Wishlist requires login (unlike the cart, which stays anonymous) - a saved-items list is
/// meaningless without a known owner to come back to it later, and there's no equivalent
/// "merge the session's wishlist into my account" need the way an anonymous cart has.
/// </summary>
[ApiController]
[Route("api/wishlist")]
[Authorize(Policy = "CustomerOnly")]
public class WishlistController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public WishlistController(ApplicationDbContext db) => _db = db;

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var saved = await _db.WishlistItems.Where(w => w.UserId == CurrentUserId)
            .OrderByDescending(w => w.CreatedAt)
            .Select(w => new { w.ProductId, w.CreatedAt })
            .ToListAsync();
        if (saved.Count == 0) return Ok(new List<WishlistItemDto>());

        var ids = saved.Select(s => s.ProductId).ToList();
        var products = await _db.Products.Include(p => p.Images).Include(p => p.Variants)
            .Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p);

        var items = saved
            .Where(s => products.ContainsKey(s.ProductId))
            .Select(s =>
            {
                var p = products[s.ProductId];
                return new WishlistItemDto(
                    p.Id, p.Name, p.Slug,
                    p.Images.OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault(),
                    p.BasePrice, p.DiscountPrice,
                    p.Variants.Any(v => v.IsActive && v.StockQty > 0),
                    s.CreatedAt);
            })
            .ToList();
        return Ok(items);
    }

    /// <summary>Just the product ids - cheap enough to fetch once on login and keep client-side
    /// so every product card/detail page can show a filled vs outline heart with no per-card
    /// network call.</summary>
    [HttpGet("ids")]
    public async Task<IActionResult> Ids()
    {
        var ids = await _db.WishlistItems.Where(w => w.UserId == CurrentUserId).Select(w => w.ProductId).ToListAsync();
        return Ok(ids);
    }

    [HttpPost]
    public async Task<IActionResult> Add(AddWishlistRequest req)
    {
        var exists = await _db.WishlistItems.AnyAsync(w => w.UserId == CurrentUserId && w.ProductId == req.ProductId);
        if (!exists)
        {
            var productExists = await _db.Products.AnyAsync(p => p.Id == req.ProductId);
            if (!productExists) return NotFound();
            _db.WishlistItems.Add(new WishlistItem { UserId = CurrentUserId, ProductId = req.ProductId });
            await _db.SaveChangesAsync();
        }
        return Ok();
    }

    [HttpDelete("{productId:guid}")]
    public async Task<IActionResult> Remove(Guid productId)
    {
        var item = await _db.WishlistItems.FirstOrDefaultAsync(w => w.UserId == CurrentUserId && w.ProductId == productId);
        if (item != null)
        {
            _db.WishlistItems.Remove(item);
            await _db.SaveChangesAsync();
        }
        return Ok();
    }
}
