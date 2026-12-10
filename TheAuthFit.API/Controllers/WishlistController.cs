using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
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
    private readonly IDataProtector _shareProtector;
    private readonly IConfiguration _config;

    public WishlistController(ApplicationDbContext db, IDataProtectionProvider dataProtection, IConfiguration config)
    {
        _db = db;
        _config = config;
        // Purpose string scopes this protector so a token minted here can never be replayed
        // against some other feature that also happens to use Data Protection down the line.
        _shareProtector = dataProtection.CreateProtector("TheAuthFit.WishlistShare.v1");
    }

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<IActionResult> List() => Ok(await GetWishlistItems(CurrentUserId));

    /// <summary>
    /// Mints (or re-mints - it's deterministic, not stored) a shareable link to this shopper's
    /// own wishlist. The token is just their user id, encrypted with the server's Data
    /// Protection keys - nobody can forge or read one without the server's keys, and nothing
    /// needs to be persisted to issue or revoke... except there's no revoke: short of rotating
    /// the server's keys (which would also break auth cookies etc.), a link shared once works
    /// until the account itself is deleted. Fine for a casual "look what I'm eyeing" share.
    /// </summary>
    [HttpGet("share-link")]
    public IActionResult ShareLink()
    {
        var token = _shareProtector.Protect(CurrentUserId.ToString());
        // Same config key ReferralsController already uses for its own shareable links -
        // Referrals:StorefrontBaseUrl should be set to the real storefront domain in production.
        var siteUrl = (_config["Referrals:StorefrontBaseUrl"] ?? _config["PublicBaseUrl"] ?? "").TrimEnd('/');
        return Ok(new WishlistShareLinkDto(token, $"{siteUrl}/wishlist/shared/{token}"));
    }

    /// <summary>
    /// Public, read-only view of someone else's wishlist via a link they shared - no login, and
    /// nothing here lets the viewer add/remove items or learn the owner's name/email/phone.
    /// An invalid, tampered, or expired-key token just 404s rather than erroring, since a stale
    /// shared link is an entirely unremarkable thing to land on.
    /// </summary>
    [HttpGet("shared/{token}")]
    [AllowAnonymous]
    public async Task<IActionResult> Shared(string token)
    {
        Guid userId;
        try
        {
            userId = Guid.Parse(_shareProtector.Unprotect(token));
        }
        catch
        {
            return NotFound();
        }
        return Ok(await GetWishlistItems(userId));
    }

    private async Task<List<WishlistItemDto>> GetWishlistItems(Guid userId)
    {
        var saved = await _db.WishlistItems.Where(w => w.UserId == userId)
            .OrderByDescending(w => w.CreatedAt)
            .Select(w => new { w.ProductId, w.CreatedAt })
            .ToListAsync();
        if (saved.Count == 0) return new List<WishlistItemDto>();

        var ids = saved.Select(s => s.ProductId).ToList();
        var products = await _db.Products.Include(p => p.Images).Include(p => p.Variants)
            .Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p);

        return saved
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
