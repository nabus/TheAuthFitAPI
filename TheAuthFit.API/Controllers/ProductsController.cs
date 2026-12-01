using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Controllers;

/// <summary>Public, unauthenticated browsing - anyone can list/search/view products.</summary>
[ApiController]
[Route("api/products")]
public class ProductsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public ProductsController(ApplicationDbContext db) => _db = db;

    /// <summary>
    /// A product is shown with the "Unisex" badge when it's explicitly tagged with the
    /// Unisex category (not inferred from having both Men and Women - a dedicated
    /// category is clearer for admins and shoppers alike).
    /// </summary>
    private static bool ComputeIsUnisex(IEnumerable<string> categorySlugs) =>
        categorySlugs.Contains("unisex", StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Browsing "men" or "women" also surfaces Unisex-tagged products (since a unisex
    /// item genuinely belongs in both sections) - every other category slug matches
    /// exactly as tagged, with no expansion.
    /// </summary>
    private static string[] ExpandCategoryFilter(string category) => category.ToLowerInvariant() switch
    {
        "men" => new[] { "men", "unisex" },
        "women" => new[] { "women", "unisex" },
        _ => new[] { category.ToLowerInvariant() }
    };

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? category, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 24)
    {
        var query = _db.Products.Include(p => p.Images).Include(p => p.Brand)
            .Include(p => p.Variants).Include(p => p.Categories)
            .Where(p => p.IsActive).AsQueryable();

        if (!string.IsNullOrWhiteSpace(category))
        {
            var slugsToMatch = ExpandCategoryFilter(category);
            query = query.Where(p => p.Categories.Any(c => slugsToMatch.Contains(c.Slug)));
        }

        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(p => p.Name.ToLower().Contains(search.ToLower()));

        var raw = await query
            .OrderByDescending(p => p.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new
            {
                p.Id, p.Name, p.Slug,
                PrimaryImageUrl = p.Images.Where(i => i.IsPrimary).Select(i => i.CardUrl).FirstOrDefault()
                    ?? p.Images.Select(i => i.CardUrl).FirstOrDefault(),
                p.BasePrice, p.DiscountPrice, BrandName = p.Brand != null ? p.Brand.Name : null,
                InStock = p.Variants.Any(v => v.IsActive && v.StockQty > 0),
                CategorySlugs = p.Categories.Select(c => c.Slug)
            })
            .ToListAsync();

        var items = raw.Select(p => new ProductListItemDto(
            p.Id, p.Name, p.Slug, p.PrimaryImageUrl, p.BasePrice, p.DiscountPrice,
            p.BrandName, p.InStock, ComputeIsUnisex(p.CategorySlugs))).ToList();

        return Ok(items);
    }

    /// <summary>
    /// "You may also like": other active products ranked by how many categories they share with
    /// this one (newest first within a tie). If few share a category it is topped up with the
    /// newest products so the strip is never empty on a small catalogue.
    /// </summary>
    [HttpGet("{slug}/related")]
    public async Task<IActionResult> Related(string slug, [FromQuery] int take = 12)
    {
        take = Math.Clamp(take, 1, 24);
        var current = await _db.Products.Where(p => p.Slug == slug && p.IsActive)
            .Select(p => new { p.Id, CategoryIds = p.Categories.Select(c => c.Id).ToList() })
            .FirstOrDefaultAsync();
        if (current is null) return NotFound();

        var raw = await _db.Products
            .Where(p => p.IsActive && p.Id != current.Id)
            .OrderByDescending(p => p.CreatedAt).Take(200)
            .Select(p => new
            {
                p.Id, p.Name, p.Slug, p.CreatedAt,
                PrimaryImageUrl = p.Images.Where(i => i.IsPrimary).Select(i => i.CardUrl).FirstOrDefault()
                    ?? p.Images.Select(i => i.CardUrl).FirstOrDefault(),
                p.BasePrice, p.DiscountPrice, BrandName = p.Brand != null ? p.Brand.Name : null,
                InStock = p.Variants.Any(v => v.IsActive && v.StockQty > 0),
                CategoryIds = p.Categories.Select(c => c.Id).ToList(),
                CategorySlugs = p.Categories.Select(c => c.Slug).ToList()
            })
            .ToListAsync();

        var items = raw
            .OrderByDescending(p => p.CategoryIds.Count(id => current.CategoryIds.Contains(id)))
            .ThenByDescending(p => p.InStock)
            .ThenByDescending(p => p.CreatedAt)
            .Take(take)
            .Select(p => new ProductListItemDto(
                p.Id, p.Name, p.Slug, p.PrimaryImageUrl, p.BasePrice, p.DiscountPrice,
                p.BrandName, p.InStock, ComputeIsUnisex(p.CategorySlugs)))
            .ToList();

        return Ok(items);
    }

    [HttpGet("{slug}")]
    public async Task<IActionResult> GetBySlug(string slug)
    {
        var p = await _db.Products
            .Include(x => x.Images).ThenInclude(i => i.ColorLookup)
            .Include(x => x.Brand).Include(x => x.Categories)
            .Include(x => x.Variants).ThenInclude(v => v.SizeLookup)
            .Include(x => x.Variants).ThenInclude(v => v.ColorLookup)
            .FirstOrDefaultAsync(x => x.Slug == slug && x.IsActive);

        if (p is null) return NotFound();

        var dto = new ProductDetailDto(
            p.Id, p.Sku, p.Name, p.Slug, p.Description,
            p.Brand?.Name, p.Categories.Select(c => c.Name).ToList(),
            ComputeIsUnisex(p.Categories.Select(c => c.Slug)), p.BasePrice, p.DiscountPrice,
            p.Images.OrderBy(i => i.SortOrder)
                .Select(i => new ProductImageDto(i.ImageUrl, i.CardUrl, i.ThumbUrl, i.ColorLookupId)).ToList(),
            p.Variants.Where(v => v.IsActive).Select(v => new ProductVariantDto(
                v.Id, v.SizeLookup?.Code, v.ColorLookupId, v.ColorLookup?.Label, v.ColorLookup?.SwatchHex,
                v.PriceOverride ?? p.DiscountPrice ?? p.BasePrice, v.StockQty, v.IsActive)).ToList());

        return Ok(dto);
    }
}
