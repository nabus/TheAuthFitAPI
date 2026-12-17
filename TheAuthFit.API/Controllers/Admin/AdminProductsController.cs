using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Full CRUD for the catalog. Reads (List/GetById) only need "AdminOnly", so a SUPPORT-role
/// admin can browse the catalog; every write (Create/Update/SetActive/Delete) additionally
/// requires "AdminManage" (SUPERADMIN/ADMIN only). Handles product + variant (size/color/
/// stock) + image (optionally color-tagged) + category tagging (many-to-many - a product can
/// belong to more than one category, e.g. a unisex item tagged as both Men and Women) in one
/// upsert, and exposes a dedicated GET-by-id shaped for prefilling the admin edit form.
/// </summary>
[ApiController]
[Route("api/admin/products")]
[Authorize(Policy = "AdminOnly")]
public class AdminProductsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly INotificationService _notifications;
    public AdminProductsController(ApplicationDbContext db, INotificationService notifications)
    {
        _db = db; _notifications = notifications;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool? isActive, [FromQuery] int? brandId, [FromQuery] int? categoryId,
        [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = _db.Products.Include(p => p.Variants).Include(p => p.Brand).Include(p => p.Categories).AsQueryable();

        if (isActive.HasValue) query = query.Where(p => p.IsActive == isActive.Value);
        if (brandId.HasValue) query = query.Where(p => p.BrandId == brandId.Value);
        if (categoryId.HasValue) query = query.Where(p => p.Categories.Any(c => c.Id == categoryId.Value));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(p => p.Name.ToLower().Contains(term) || p.Sku.ToLower().Contains(term));
        }

        var totalCount = await query.CountAsync();
        var items = await query.OrderByDescending(p => p.CreatedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(p => new
            {
                p.Id, p.Sku, p.Name, p.IsActive, p.BasePrice, p.DiscountPrice,
                BrandName = p.Brand != null ? p.Brand.Name : null,
                TotalStock = p.Variants.Sum(v => v.StockQty)
            }).ToListAsync();
        return Ok(new { items, totalCount, page, pageSize });
    }

    /// <summary>Full editable shape for one product - used to prefill the admin edit form.</summary>
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(Guid id)
    {
        var p = await _db.Products.Include(x => x.Images).Include(x => x.Variants).Include(x => x.Categories)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (p is null) return NotFound();

        var dto = new AdminProductDetailDto(
            p.Id, p.Sku, p.Name, p.Slug, p.Description, p.BrandId, p.Categories.Select(c => c.Id).ToList(),
            p.BasePrice, p.DiscountPrice, p.GstPercent,
            p.Images.OrderBy(i => i.SortOrder).Select(i => new AdminProductImageDto(
                i.Id, i.ImageUrl, i.CardUrl, i.ThumbUrl, i.ColorLookupId)).ToList(),
            p.Variants.Select(v => new AdminProductVariantDto(v.Id, v.SizeLookupId, v.ColorLookupId,
                v.VariantSku, v.PriceOverride, v.StockQty, v.ReorderLevel, v.AllowPreorder, v.PreorderEta)).ToList(),
            p.FabricDetails);

        return Ok(dto);
    }

    [Authorize(Policy = "AdminManage")]
    [HttpPost]
    public async Task<IActionResult> Create(UpsertProductRequest req)
    {
        if (req.CategoryIds is null || req.CategoryIds.Count == 0)
            return BadRequest(new { message = "At least one category is required (Men/Women/Kids/Unisex/Accessories)." });

        var product = new Product
        {
            Sku = req.Sku, Name = req.Name, Slug = req.Slug, Description = req.Description,
            BrandId = req.BrandId, FabricDetails = req.FabricDetails,
            BasePrice = req.BasePrice, DiscountPrice = req.DiscountPrice, GstPercent = req.GstPercent
        };
        product.Images = req.Images.Select((img, i) => new ProductImage
        {
            ImageUrl = img.DetailUrl, CardUrl = img.CardUrl, ThumbUrl = img.ThumbUrl,
            ColorLookupId = img.ColorLookupId, IsPrimary = i == 0, SortOrder = i
        }).ToList();
        product.Variants = req.Variants.Select(v => new ProductVariant
        {
            SizeLookupId = v.SizeLookupId, ColorLookupId = v.ColorLookupId,
            VariantSku = v.VariantSku, PriceOverride = v.PriceOverride,
            StockQty = v.StockQty, ReorderLevel = v.ReorderLevel,
            AllowPreorder = v.AllowPreorder, PreorderEta = v.PreorderEta
        }).ToList();

        if (req.CategoryIds.Count > 0)
            product.Categories = await _db.Categories.Where(c => req.CategoryIds.Contains(c.Id)).ToListAsync();

        _db.Products.Add(product);
        await _db.SaveChangesAsync();
        return CreatedAtAction(nameof(GetById), new { id = product.Id }, new { product.Id });
    }

    [Authorize(Policy = "AdminManage")]
    [HttpPut("{id}")]
    public async Task<IActionResult> Update(Guid id, UpsertProductRequest req)
    {
        if (req.CategoryIds is null || req.CategoryIds.Count == 0)
            return BadRequest(new { message = "At least one category is required (Men/Women/Kids/Unisex/Accessories)." });

        var product = await _db.Products.Include(p => p.Images).Include(p => p.Variants).Include(p => p.Categories)
            .FirstOrDefaultAsync(p => p.Id == id);
        if (product is null) return NotFound();

        product.Name = req.Name; product.Slug = req.Slug; product.Description = req.Description;
        product.BrandId = req.BrandId; product.FabricDetails = req.FabricDetails;
        product.BasePrice = req.BasePrice; product.DiscountPrice = req.DiscountPrice;
        product.GstPercent = req.GstPercent; product.UpdatedAt = DateTime.UtcNow;

        product.Categories.Clear();
        if (req.CategoryIds.Count > 0)
        {
            var categories = await _db.Categories.Where(c => req.CategoryIds.Contains(c.Id)).ToListAsync();
            foreach (var c in categories) product.Categories.Add(c);
        }

        _db.ProductImages.RemoveRange(product.Images);
        product.Images = req.Images.Select((img, i) => new ProductImage
        {
            ProductId = product.Id, ImageUrl = img.DetailUrl, CardUrl = img.CardUrl, ThumbUrl = img.ThumbUrl,
            ColorLookupId = img.ColorLookupId, IsPrimary = i == 0, SortOrder = i
        }).ToList();

        var incomingIds = req.Variants.Where(v => v.Id.HasValue).Select(v => v.Id!.Value).ToHashSet();
        var toRemove = product.Variants.Where(v => !incomingIds.Contains(v.Id)).ToList();
        _db.ProductVariants.RemoveRange(toRemove);

        // New variants are inserted explicitly via DbSet.AddRange rather than
        // product.Variants.Add(...): ProductVariant.Id is a client-generated Guid (already
        // set by the time this object exists in C#), so EF's change tracker would otherwise
        // mistake a brand-new row added to this already-tracked product for an existing one
        // and try to UPDATE it instead of INSERT it - the same gotcha fixed earlier for
        // review photos and addresses.
        var newVariants = new List<ProductVariant>();
        // Variants whose stock just crossed from zero back up to positive - checked before
        // each existing variant's StockQty is overwritten below, so AdminInventoryController's
        // own back-in-stock trigger isn't the only path that can fire it (admin can also just
        // retype the stock number directly on this form).
        var backInStockVariantIds = new List<Guid>();
        foreach (var v in req.Variants)
        {
            var existing = product.Variants.FirstOrDefault(x => x.Id == v.Id);
            if (existing != null)
            {
                var wasOutOfStock = existing.StockQty <= 0;
                existing.SizeLookupId = v.SizeLookupId; existing.ColorLookupId = v.ColorLookupId;
                existing.VariantSku = v.VariantSku; existing.PriceOverride = v.PriceOverride;
                existing.StockQty = v.StockQty; existing.ReorderLevel = v.ReorderLevel;
                existing.AllowPreorder = v.AllowPreorder; existing.PreorderEta = v.PreorderEta;
                if (wasOutOfStock && v.StockQty > 0) backInStockVariantIds.Add(existing.Id);
            }
            else
            {
                newVariants.Add(new ProductVariant
                {
                    ProductId = product.Id, SizeLookupId = v.SizeLookupId, ColorLookupId = v.ColorLookupId,
                    VariantSku = v.VariantSku, PriceOverride = v.PriceOverride,
                    StockQty = v.StockQty, ReorderLevel = v.ReorderLevel,
                    AllowPreorder = v.AllowPreorder, PreorderEta = v.PreorderEta
                });
            }
        }
        // Resolved before SaveChanges purely to read each new variant's size label (newVariants
        // only has SizeLookupId at this point, not the loaded SizeLookup navigation) - needed so
        // NotifyVariantAvailableAsync can match against VariantAvailabilityAlert rows, which
        // store the plain label rather than the FK (see that entity's own comment for why).
        var newVariantCombos = new List<(string Size, int? ColorLookupId)>();
        if (newVariants.Count > 0)
        {
            _db.ProductVariants.AddRange(newVariants);
            var sizeIds = newVariants.Where(v => v.SizeLookupId.HasValue).Select(v => v.SizeLookupId!.Value).Distinct().ToList();
            var sizeLabels = await _db.LookupValues.Where(l => sizeIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Label);
            foreach (var v in newVariants)
                if (v.SizeLookupId.HasValue && sizeLabels.TryGetValue(v.SizeLookupId.Value, out var label))
                    newVariantCombos.Add((label, v.ColorLookupId));
        }

        await _db.SaveChangesAsync();

        foreach (var variantId in backInStockVariantIds)
            await _notifications.NotifyBackInStockAsync(variantId);
        foreach (var (size, colorId) in newVariantCombos)
            await _notifications.NotifyVariantAvailableAsync(product.Id, size, colorId);

        return NoContent();
    }

    [Authorize(Policy = "AdminManage")]
    [HttpPatch("{id}/active")]
    public async Task<IActionResult> SetActive(Guid id, [FromQuery] bool isActive)
    {
        var product = await _db.Products.FindAsync(id);
        if (product is null) return NotFound();
        product.IsActive = isActive;
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [Authorize(Policy = "AdminManage")]
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var product = await _db.Products.FindAsync(id);
        if (product is null) return NotFound();
        _db.Products.Remove(product); // consider soft-delete (IsActive=false) in production
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Current "Frequently bought together" picks for this product, in display order -
    /// prefills the picker on the admin edit form.</summary>
    [HttpGet("{id}/pairings")]
    public async Task<IActionResult> GetPairings(Guid id)
    {
        var pairings = await _db.ProductPairings.Where(pp => pp.ProductId == id)
            .OrderBy(pp => pp.SortOrder)
            .Select(pp => new AdminProductPairingDto(
                pp.PairedProductId, pp.PairedProduct!.Name, pp.PairedProduct.Sku,
                pp.PairedProduct.Images.OrderBy(i => i.SortOrder).Select(i => i.ThumbUrl).FirstOrDefault(),
                pp.PairedProduct.IsActive))
            .ToListAsync();
        return Ok(pairings);
    }

    /// <summary>
    /// Replaces this product's whole "Frequently bought together" set in one go (not a patch) -
    /// capped at 3 and silently drops the product itself if it's somehow in the list, rather
    /// than erroring, since the admin picker UI should never be able to produce that anyway.
    /// </summary>
    [Authorize(Policy = "AdminManage")]
    [HttpPut("{id}/pairings")]
    public async Task<IActionResult> SetPairings(Guid id, UpdateProductPairingsRequest req)
    {
        var product = await _db.Products.FindAsync(id);
        if (product is null) return NotFound();

        var pairedIds = (req.PairedProductIds ?? new()).Where(pid => pid != id).Distinct().Take(3).ToList();
        if (pairedIds.Count > 0)
        {
            var validCount = await _db.Products.CountAsync(p => pairedIds.Contains(p.Id));
            if (validCount != pairedIds.Count)
                return BadRequest(new { message = "One or more selected products could not be found." });
        }

        var existing = await _db.ProductPairings.Where(pp => pp.ProductId == id).ToListAsync();
        _db.ProductPairings.RemoveRange(existing);
        for (var i = 0; i < pairedIds.Count; i++)
            _db.ProductPairings.Add(new ProductPairing { ProductId = id, PairedProductId = pairedIds[i], SortOrder = i });

        await _db.SaveChangesAsync();
        return NoContent();
    }
}
