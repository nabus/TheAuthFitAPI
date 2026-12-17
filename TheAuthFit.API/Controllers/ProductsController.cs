using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>Public, unauthenticated browsing - anyone can list/search/view products.</summary>
[ApiController]
[Route("api/products")]
public class ProductsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IMemoryCache _cache;
    public ProductsController(ApplicationDbContext db, IMemoryCache cache) { _db = db; _cache = cache; }

    // Both aggregates below scan OrderItems/ProductReviews across the whole catalogue, so
    // they're cached instead of being recomputed on every product-list request. The TTL here
    // is just a safety net in case something changes data without going through the normal
    // controllers below - in the normal path, ReviewsController evicts RatingStats the moment
    // a review is saved/deleted, and AdminOrdersController evicts BestsellerIds the moment an
    // order's status changes, so a new rating or sale is reflected on the very next request,
    // not after a wait.
    private static readonly TimeSpan AggregateCacheTtl = TimeSpan.FromMinutes(10);

    // "Runs small/large" hint thresholds (see SizeFitHint) - deliberately conservative: a
    // handful of exchanges isn't a pattern, and a near-even split isn't a clear signal either,
    // so both a minimum sample and a clear majority are required before anything is shown.
    private const int MinSizeFitSampleSize = 5;
    private const decimal SizeFitMajorityThreshold = 0.6m;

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

    /// <summary>
    /// Shared by List() and FilterOptions() so the two can never drift apart - FilterOptions
    /// needs to compute the price range and available colors for exactly the same set of
    /// products that List() would return for this category/type/search, just without the price/
    /// color filters themselves (so picking a color doesn't shrink the color checklist down
    /// to just itself).
    ///
    /// "category" and "type" are two independent filter dimensions over the same
    /// product_categories tagging - "category" is who it's for (Men/Women/Unisex/Accessories),
    /// "type" is what it is (Gym Wear/Sportswear/Yoga/Gear & Accessories). A product can be
    /// tagged with one of each ("Men" + "Gym Wear") and both filters AND together, same as the
    /// price/color/size/brand filters below - there's no parent/child relationship between them
    /// in the categories table, just two tags on the same row.
    /// </summary>
    private IQueryable<Product> FilterByCategoryAndSearch(IQueryable<Product> query, string? category, string? type, string? search)
    {
        if (!string.IsNullOrWhiteSpace(category))
        {
            var slugsToMatch = ExpandCategoryFilter(category);
            query = query.Where(p => p.Categories.Any(c => slugsToMatch.Contains(c.Slug)));
        }

        if (!string.IsNullOrWhiteSpace(type))
        {
            var typeSlug = type.ToLowerInvariant();
            query = query.Where(p => p.Categories.Any(c => c.Slug == typeSlug));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            // Matches the product's own name, its brand, any category it's tagged with, or any
            // color one of its active variants comes in - so searching "blue" or "nike" surfaces
            // the right products even when that word isn't in the product name itself, same as
            // clicking a color/brand/category suggestion from the typeahead below.
            var term = search.ToLower();
            query = query.Where(p =>
                p.Name.ToLower().Contains(term) ||
                (p.Brand != null && p.Brand.Name.ToLower().Contains(term)) ||
                p.Categories.Any(c => c.Name.ToLower().Contains(term)) ||
                p.Variants.Any(v => v.IsActive && v.ColorLookup != null && v.ColorLookup.Label.ToLower().Contains(term)));
        }

        return query;
    }

    /// <summary>Parses the comma-separated "colors=3,7,12" query param into color-lookup ids, silently
    /// dropping anything that isn't a valid integer rather than failing the whole request.</summary>
    private static int[] ParseColorIds(string? colors) => ParseLookupIds(colors);

    /// <summary>Same parsing as ParseColorIds, for the "sizes=4,5" query param - shares the same
    /// LookupValue table (just a different LookupType), so the same int-id parsing applies.</summary>
    private static int[] ParseSizeIds(string? sizes) => ParseLookupIds(sizes);

    private static int[] ParseLookupIds(string? csv) =>
        string.IsNullOrWhiteSpace(csv)
            ? Array.Empty<int>()
            : csv.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => int.TryParse(s.Trim(), out var id) ? id : (int?)null)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .ToArray();

    /// <summary>
    /// Average rating + review count per product, for the product card's rating pill. Only
    /// IsVisible reviews count (a hidden/moderated review shouldn't move the public average).
    /// A product with no visible reviews simply has no entry in the returned dictionary, so
    /// callers should treat a missing key as "no rating yet" rather than a 0-star rating.
    /// Computed catalogue-wide (not scoped to the ids the caller happens to need) and cached -
    /// see AggregateCacheTtl above - since it's cheap to look up a handful of ids out of the
    /// full dictionary in memory, but not cheap to re-run the GROUP BY on every request.
    /// </summary>
    private async Task<Dictionary<Guid, (double Average, int Count)>> GetRatingStats()
    {
        var cached = await _cache.GetOrCreateAsync(ProductAggregateCacheKeys.RatingStats, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = AggregateCacheTtl;
            var grouped = await _db.ProductReviews
                .Where(r => r.IsVisible)
                .GroupBy(r => r.ProductId)
                .Select(g => new { ProductId = g.Key, Average = g.Average(r => (double)r.Rating), Count = g.Count() })
                .ToListAsync();

            return grouped.ToDictionary(g => g.ProductId, g => (g.Average, g.Count));
        });

        return cached!;
    }

    private static readonly string[] CompletedSaleStatuses = { "PAID", "PACKED", "SHIPPED", "DELIVERED" };
    private const int BestsellerCount = 10;

    /// <summary>
    /// The catalogue-wide top sellers by units sold, counted from orders that actually paid
    /// (PAID/PACKED/SHIPPED/DELIVERED - a cancelled or still-unpaid order doesn't count towards
    /// "people are buying this"). Ranked across the whole catalogue, not per page or category,
    /// so the bestseller badge means the same thing wherever it appears. Cached - see
    /// AggregateCacheTtl above - so a burst of shop-page traffic doesn't re-run this scan once
    /// per request; worth moving to a nightly materialized view instead if the orders table
    /// grows large enough that even a cache-miss recompute becomes slow.
    /// </summary>
    private async Task<HashSet<Guid>> GetBestsellerProductIds()
    {
        var cached = await _cache.GetOrCreateAsync(ProductAggregateCacheKeys.BestsellerIds, async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = AggregateCacheTtl;
            var topSellers = await (
                from oi in _db.OrderItems
                join o in _db.Orders on oi.OrderId equals o.Id
                join v in _db.ProductVariants on oi.VariantId equals v.Id
                where CompletedSaleStatuses.Contains(o.Status)
                group oi by v.ProductId into g
                orderby g.Sum(x => x.Quantity) descending
                select g.Key)
                .Take(BestsellerCount)
                .ToListAsync();

            return topSellers.ToHashSet();
        });

        return cached!;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? category, [FromQuery] string? type, [FromQuery] string? search,
        [FromQuery] decimal? minPrice, [FromQuery] decimal? maxPrice, [FromQuery] string? colors,
        [FromQuery] string? sizes, [FromQuery] string? brands, [FromQuery] double? minRating,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 24)
    {
        var query = _db.Products.Include(p => p.Images).Include(p => p.Brand)
            .Include(p => p.Variants).Include(p => p.Categories)
            .Where(p => p.IsActive).AsQueryable();

        query = FilterByCategoryAndSearch(query, category, type, search);

        // Filtered against the effective price - what the shopper actually pays - not the
        // pre-discount BasePrice, so the slider matches what's shown on the card.
        if (minPrice.HasValue) query = query.Where(p => (p.DiscountPrice ?? p.BasePrice) >= minPrice.Value);
        if (maxPrice.HasValue) query = query.Where(p => (p.DiscountPrice ?? p.BasePrice) <= maxPrice.Value);

        var colorIds = ParseColorIds(colors);
        if (colorIds.Length > 0)
            query = query.Where(p => p.Variants.Any(v => v.IsActive && v.ColorLookupId != null && colorIds.Contains(v.ColorLookupId.Value)));

        var sizeIds = ParseSizeIds(sizes);
        if (sizeIds.Length > 0)
            query = query.Where(p => p.Variants.Any(v => v.IsActive && v.SizeLookupId != null && sizeIds.Contains(v.SizeLookupId.Value)));

        var brandIds = ParseLookupIds(brands);
        if (brandIds.Length > 0)
            query = query.Where(p => p.BrandId != null && brandIds.Contains(p.BrandId.Value));

        // minRating has no direct nav property to filter on (Product.Reviews doesn't exist -
        // ratings live in the separate ProductReviews table, aggregated elsewhere via
        // GetRatingStats' cached dictionary). A correlated subquery here is the one place that
        // dictionary doesn't help, since it needs to run inside the SQL WHERE before paging.
        if (minRating.HasValue)
        {
            var qualifyingProductIds = _db.ProductReviews
                .Where(r => r.IsVisible)
                .GroupBy(r => r.ProductId)
                .Where(g => g.Average(r => (double)r.Rating) >= minRating.Value)
                .Select(g => g.Key);
            query = query.Where(p => qualifyingProductIds.Contains(p.Id));
        }

        var raw = await query
            .OrderByDescending(p => p.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new
            {
                p.Id, p.Name, p.Slug,
                // When a color filter is active, show the image for one of the filtered colors
                // (if the product has one) instead of the product's default primary image -
                // otherwise a shopper filtering for White could still see a Black card here,
                // which reads as if the color filter did nothing.
                PrimaryImageUrl = (colorIds.Length > 0
                        ? p.Images.Where(i => i.ColorLookupId != null && colorIds.Contains(i.ColorLookupId.Value))
                            .OrderByDescending(i => i.IsPrimary).ThenBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
                        : null)
                    ?? p.Images.Where(i => i.IsPrimary).OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
                    ?? p.Images.OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault(),
                // Same ordering as PrimaryImageUrl above, so this always resolves to the color
                // tagged on that exact same image row - never a different, coincidentally-first one.
                PrimaryColorLookupId = (colorIds.Length > 0
                        ? p.Images.Where(i => i.ColorLookupId != null && colorIds.Contains(i.ColorLookupId.Value))
                            .OrderByDescending(i => i.IsPrimary).ThenBy(i => i.SortOrder).Select(i => (int?)i.ColorLookupId).FirstOrDefault()
                        : null)
                    ?? p.Images.Where(i => i.IsPrimary).OrderBy(i => i.SortOrder).Select(i => i.ColorLookupId).FirstOrDefault()
                    ?? p.Images.OrderBy(i => i.SortOrder).Select(i => i.ColorLookupId).FirstOrDefault(),
                p.BasePrice, p.DiscountPrice, BrandName = p.Brand != null ? p.Brand.Name : null,
                InStock = p.Variants.Any(v => v.IsActive && v.StockQty > 0),
                TotalStockQty = p.Variants.Where(v => v.IsActive).Sum(v => (int?)v.StockQty) ?? 0,
                CategorySlugs = p.Categories.Select(c => c.Slug)
            })
            .ToListAsync();

        var ratings = await GetRatingStats();
        var bestsellers = await GetBestsellerProductIds();

        var items = raw.Select(p =>
        {
            ratings.TryGetValue(p.Id, out var rating);
            return new ProductListItemDto(
                p.Id, p.Name, p.Slug, p.PrimaryImageUrl, p.PrimaryColorLookupId, p.BasePrice, p.DiscountPrice,
                p.BrandName, p.InStock, ComputeIsUnisex(p.CategorySlugs),
                rating.Count > 0 ? Math.Round(rating.Average, 1) : null, rating.Count,
                bestsellers.Contains(p.Id), p.TotalStockQty);
        }).ToList();

        return Ok(items);
    }

    /// <summary>
    /// Bounds + options for the shop page's filter sidebar: the effective price range and the
    /// colors actually available, for this category/search context - deliberately NOT narrowed
    /// by the price/color filters themselves (see FilterByCategoryAndSearch), so adjusting the
    /// price slider or ticking a color box doesn't make other, still-valid options disappear
    /// from the checklist.
    /// </summary>
    [HttpGet("filter-options")]
    public async Task<IActionResult> FilterOptions([FromQuery] string? category, [FromQuery] string? type, [FromQuery] string? search)
    {
        var query = FilterByCategoryAndSearch(_db.Products.Where(p => p.IsActive), category, type, search);

        var prices = await query.Select(p => p.DiscountPrice ?? p.BasePrice).ToListAsync();
        var minPrice = prices.Count > 0 ? prices.Min() : 0m;
        var maxPrice = prices.Count > 0 ? prices.Max() : 0m;

        var colorIds = await query
            .SelectMany(p => p.Variants.Where(v => v.IsActive && v.ColorLookupId != null).Select(v => v.ColorLookupId!.Value))
            .Distinct()
            .ToListAsync();

        var colors = await _db.LookupValues
            .Where(l => l.IsActive && colorIds.Contains(l.Id))
            .OrderBy(l => l.SortOrder)
            .Select(l => new LookupValueDto(l.Id, l.Code, l.Label, l.SortOrder, l.IsActive, l.SwatchHex))
            .ToListAsync();

        var sizeIds = await query
            .SelectMany(p => p.Variants.Where(v => v.IsActive && v.SizeLookupId != null).Select(v => v.SizeLookupId!.Value))
            .Distinct()
            .ToListAsync();

        var sizes = await _db.LookupValues
            .Where(l => l.IsActive && sizeIds.Contains(l.Id))
            .OrderBy(l => l.SortOrder)
            .Select(l => new LookupValueDto(l.Id, l.Code, l.Label, l.SortOrder, l.IsActive, l.SwatchHex))
            .ToListAsync();

        var brands = await query
            .Where(p => p.BrandId != null && p.Brand!.IsActive)
            .Select(p => new { p.Brand!.Id, p.Brand.Name })
            .Distinct()
            .OrderBy(b => b.Name)
            .Select(b => new BrandOptionDto(b.Id, b.Name))
            .ToListAsync();

        return Ok(new ProductFilterOptionsDto(minPrice, maxPrice, colors, sizes, brands));
    }

    /// <summary>
    /// Header search typeahead: fires on every keystroke (once the component debounces it), so
    /// it stays cheap - no rating/bestseller lookups, just category/brand name matches (with a
    /// real product count each) plus the 3 newest matching products for a quick visual preview.
    /// Under 2 characters returns nothing rather than a near-useless "everything matches" list.
    /// </summary>
    [HttpGet("search-suggestions")]
    public async Task<IActionResult> SearchSuggestions([FromQuery] string? q)
    {
        var query = (q ?? "").Trim();
        if (query.Length < 2) return Ok(new SearchSuggestionsDto(query, 0, new(), new()));

        var term = query.ToLower();

        var categoryMatches = await _db.Categories
            .Where(c => c.IsActive && c.Name.ToLower().Contains(term))
            .Select(c => new { c.Name, c.Slug, Count = c.Products.Count(p => p.IsActive) })
            .Where(c => c.Count > 0)
            .OrderByDescending(c => c.Count)
            .Take(3)
            .ToListAsync();

        var brandMatches = await _db.Brands
            .Where(b => b.IsActive && b.Name.ToLower().Contains(term))
            .Select(b => new { b.Name, Count = _db.Products.Count(p => p.IsActive && p.BrandId == b.Id) })
            .Where(b => b.Count > 0)
            .OrderByDescending(b => b.Count)
            .Take(3)
            .ToListAsync();

        // Colors matched separately from the price/color filter's own color list (FilterOptions):
        // here any active color works, regardless of category/search context, since the
        // typeahead fires globally. Count is distinct products (not variants) wearing that
        // color, across an active product with at least one active variant in it.
        var colorLookups = await _db.LookupValues.Include(l => l.LookupType)
            .Where(l => l.IsActive && l.LookupType!.Code == "COLOR" && l.Label.ToLower().Contains(term))
            .Select(l => new { l.Id, l.Label, l.SwatchHex })
            .ToListAsync();

        var colorMatches = new List<SearchMatchDto>();
        if (colorLookups.Count > 0)
        {
            var colorIds = colorLookups.Select(c => c.Id).ToList();
            var colorCounts = await _db.ProductVariants
                .Where(v => v.IsActive && v.ColorLookupId != null && colorIds.Contains(v.ColorLookupId.Value) && v.Product!.IsActive)
                .Select(v => new { v.ColorLookupId, v.ProductId })
                .Distinct()
                .GroupBy(x => x.ColorLookupId)
                .Select(g => new { ColorId = g.Key!.Value, Count = g.Count() })
                .ToListAsync();

            colorMatches = colorLookups
                .Join(colorCounts, c => c.Id, cc => cc.ColorId,
                    (c, cc) => new SearchMatchDto(c.Label, "color", cc.Count, null, c.Id, c.SwatchHex))
                .ToList();
        }

        var matches = categoryMatches.Select(c => new SearchMatchDto(c.Name, "category", c.Count, c.Slug, null, null))
            .Concat(brandMatches.Select(b => new SearchMatchDto(b.Name, "brand", b.Count, null, null, null)))
            .Concat(colorMatches)
            .OrderByDescending(m => m.Count)
            .Take(4)
            .ToList();

        var productQuery = FilterByCategoryAndSearch(_db.Products.Where(p => p.IsActive), null, null, query);
        var totalCount = await productQuery.CountAsync();

        var previewRaw = await productQuery
            .OrderByDescending(p => p.CreatedAt)
            .Take(3)
            .Select(p => new
            {
                p.Name, p.Slug, p.BasePrice, p.DiscountPrice,
                PrimaryImageUrl = p.Images.Where(i => i.IsPrimary).Select(i => i.CardUrl).FirstOrDefault()
                    ?? p.Images.Select(i => i.CardUrl).FirstOrDefault()
            })
            .ToListAsync();

        var products = previewRaw
            .Select(p => new SearchPreviewProductDto(p.Name, p.Slug, p.PrimaryImageUrl, p.BasePrice, p.DiscountPrice))
            .ToList();

        return Ok(new SearchSuggestionsDto(query, totalCount, matches, products));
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
                PrimaryImageUrl = p.Images.Where(i => i.IsPrimary).OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
                    ?? p.Images.OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault(),
                PrimaryColorLookupId = p.Images.Where(i => i.IsPrimary).OrderBy(i => i.SortOrder).Select(i => i.ColorLookupId).FirstOrDefault()
                    ?? p.Images.OrderBy(i => i.SortOrder).Select(i => i.ColorLookupId).FirstOrDefault(),
                p.BasePrice, p.DiscountPrice, BrandName = p.Brand != null ? p.Brand.Name : null,
                InStock = p.Variants.Any(v => v.IsActive && v.StockQty > 0),
                TotalStockQty = p.Variants.Where(v => v.IsActive).Sum(v => (int?)v.StockQty) ?? 0,
                CategoryIds = p.Categories.Select(c => c.Id).ToList(),
                CategorySlugs = p.Categories.Select(c => c.Slug).ToList()
            })
            .ToListAsync();

        var ranked = raw
            .OrderByDescending(p => p.CategoryIds.Count(id => current.CategoryIds.Contains(id)))
            .ThenByDescending(p => p.InStock)
            .ThenByDescending(p => p.CreatedAt)
            .Take(take)
            .ToList();

        var ratings = await GetRatingStats();
        var bestsellers = await GetBestsellerProductIds();

        var items = ranked.Select(p =>
        {
            ratings.TryGetValue(p.Id, out var rating);
            return new ProductListItemDto(
                p.Id, p.Name, p.Slug, p.PrimaryImageUrl, p.PrimaryColorLookupId, p.BasePrice, p.DiscountPrice,
                p.BrandName, p.InStock, ComputeIsUnisex(p.CategorySlugs),
                rating.Count > 0 ? Math.Round(rating.Average, 1) : null, rating.Count,
                bestsellers.Contains(p.Id), p.TotalStockQty);
        }).ToList();

        return Ok(items);
    }

    /// <summary>
    /// Admin-curated "Frequently bought together" - up to 3 products, in the admin's chosen
    /// order (see AdminProductsController.GetPairings/SetPairings). Deliberately NOT inferred
    /// from order history; a pairing that's gone inactive since it was picked is silently
    /// skipped rather than shown as a dead card. SoleVariantId is set only when the paired
    /// product has exactly one active variant (e.g. a one-size accessory) - the frontend uses
    /// that to offer a one-click add, and otherwise links to the product page so the shopper
    /// can pick a size/color first.
    /// </summary>
    [HttpGet("{slug}/frequently-bought-together")]
    public async Task<IActionResult> FrequentlyBoughtTogether(string slug)
    {
        var productId = await _db.Products.Where(p => p.Slug == slug && p.IsActive)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        if (productId is null) return NotFound();

        var pairedIds = await _db.ProductPairings.Where(pp => pp.ProductId == productId)
            .OrderBy(pp => pp.SortOrder).Select(pp => pp.PairedProductId).ToListAsync();
        if (pairedIds.Count == 0) return Ok(new List<ProductPairingItemDto>());

        var raw = await _db.Products.Where(p => pairedIds.Contains(p.Id) && p.IsActive)
            .Select(p => new
            {
                p.Id, p.Name, p.Slug,
                PrimaryImageUrl = p.Images.Where(i => i.IsPrimary).OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault()
                    ?? p.Images.OrderBy(i => i.SortOrder).Select(i => i.CardUrl).FirstOrDefault(),
                PrimaryColorLookupId = p.Images.Where(i => i.IsPrimary).OrderBy(i => i.SortOrder).Select(i => i.ColorLookupId).FirstOrDefault()
                    ?? p.Images.OrderBy(i => i.SortOrder).Select(i => i.ColorLookupId).FirstOrDefault(),
                p.BasePrice, p.DiscountPrice, BrandName = p.Brand != null ? p.Brand.Name : null,
                InStock = p.Variants.Any(v => v.IsActive && v.StockQty > 0),
                TotalStockQty = p.Variants.Where(v => v.IsActive).Sum(v => (int?)v.StockQty) ?? 0,
                CategorySlugs = p.Categories.Select(c => c.Slug).ToList(),
                SoleVariantId = p.Variants.Count(v => v.IsActive) == 1 ? p.Variants.First(v => v.IsActive).Id : (Guid?)null
            }).ToListAsync();

        var byId = raw.ToDictionary(x => x.Id);
        var ratings = await GetRatingStats();
        var bestsellers = await GetBestsellerProductIds();

        var items = pairedIds.Where(byId.ContainsKey).Select(pid =>
        {
            var p = byId[pid];
            ratings.TryGetValue(p.Id, out var rating);
            return new ProductPairingItemDto(
                p.Id, p.Name, p.Slug, p.PrimaryImageUrl, p.PrimaryColorLookupId, p.BasePrice, p.DiscountPrice,
                p.BrandName, p.InStock, ComputeIsUnisex(p.CategorySlugs),
                rating.Count > 0 ? Math.Round(rating.Average, 1) : null, rating.Count,
                bestsellers.Contains(p.Id), p.TotalStockQty, p.SoleVariantId);
        }).ToList();

        return Ok(items);
    }

    /// <summary>
    /// "Runs small/large" hint, derived from WRONG_SIZE exchange history: a shopper exchanging
    /// into a bigger size means the size they bought ran small, and vice versa. Only exchanges
    /// (not plain refunds, which carry no "exchanged to" size) on APPROVED/COMPLETED returns
    /// count - a still-pending or rejected request hasn't been vetted as a genuine sizing issue.
    /// Returns Hint: null until both MinSizeFitSampleSize usable exchanges exist for this
    /// product AND one direction has a clear majority (SizeFitMajorityThreshold) - a noisy or
    /// near-even split shows nothing rather than a misleading guess.
    /// </summary>
    [HttpGet("{slug}/size-fit-hint")]
    public async Task<IActionResult> SizeFitHint(string slug)
    {
        var productId = await _db.Products.Where(p => p.Slug == slug && p.IsActive)
            .Select(p => (Guid?)p.Id).FirstOrDefaultAsync();
        if (productId is null) return NotFound();

        var qualifying = await _db.ReturnRequests
            .Where(r => r.Reason == "WRONG_SIZE" && r.Type == "EXCHANGE" && r.ExchangeToSizeSnapshot != null
                && (r.Status == "APPROVED" || r.Status == "COMPLETED"))
            .Join(_db.OrderItems, r => r.OrderItemId, oi => oi.Id,
                (r, oi) => new { r.ExchangeToSizeSnapshot, oi.SizeSnapshot, oi.VariantId })
            .Join(_db.ProductVariants, x => x.VariantId, v => v.Id,
                (x, v) => new { x.ExchangeToSizeSnapshot, x.SizeSnapshot, v.ProductId })
            .Where(x => x.ProductId == productId)
            .ToListAsync();

        var sizeOrder = await _db.LookupValues.Where(l => l.LookupType!.Code == "SIZE")
            .ToDictionaryAsync(l => l.Label, l => l.SortOrder);

        int ranSmall = 0, ranLarge = 0, usable = 0;
        foreach (var q in qualifying)
        {
            if (q.SizeSnapshot is null || q.ExchangeToSizeSnapshot is null) continue;
            if (!sizeOrder.TryGetValue(q.SizeSnapshot, out var fromOrder)) continue;
            if (!sizeOrder.TryGetValue(q.ExchangeToSizeSnapshot, out var toOrder)) continue;
            if (toOrder == fromOrder) continue;

            usable++;
            if (toOrder > fromOrder) ranSmall++; // exchanged UP a size - the one they bought ran small
            else ranLarge++; // exchanged DOWN a size - the one they bought ran large
        }

        if (usable < MinSizeFitSampleSize) return Ok(new SizeFitHintDto(null, usable));

        string? hint = null;
        if ((decimal)ranSmall / usable >= SizeFitMajorityThreshold) hint = "RUNS_SMALL";
        else if ((decimal)ranLarge / usable >= SizeFitMajorityThreshold) hint = "RUNS_LARGE";

        return Ok(new SizeFitHintDto(hint, usable));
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
                v.PriceOverride ?? p.DiscountPrice ?? p.BasePrice, v.StockQty, v.IsActive,
                v.AllowPreorder, v.PreorderEta)).ToList(),
            p.FabricDetails);

        return Ok(dto);
    }
}
