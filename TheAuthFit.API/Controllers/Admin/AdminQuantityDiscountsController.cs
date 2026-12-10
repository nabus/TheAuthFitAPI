using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>CRUD for the store-wide "buy more, save more" tiers - see QuantityDiscountTier's
/// own doc comment and OrdersController.ComputePricing for how a tier is picked and applied.</summary>
[ApiController]
[Route("api/admin/quantity-discounts")]
[Authorize(Policy = "AdminOnly")]
public class AdminQuantityDiscountsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public AdminQuantityDiscountsController(ApplicationDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var tiers = await _db.QuantityDiscountTiers.OrderBy(t => t.MinQty)
            .Select(t => new QuantityDiscountTierDto(t.Id, t.MinQty, t.DiscountPercent, t.IsActive))
            .ToListAsync();
        return Ok(tiers);
    }

    [Authorize(Policy = "AdminManage")]
    [HttpPost]
    public async Task<IActionResult> Create(UpsertQuantityDiscountTierRequest req)
    {
        if (req.MinQty < 1) return BadRequest(new { message = "Minimum quantity must be at least 1." });
        if (req.DiscountPercent <= 0 || req.DiscountPercent > 100)
            return BadRequest(new { message = "Discount percent must be between 0 and 100." });

        var tier = new QuantityDiscountTier { MinQty = req.MinQty, DiscountPercent = req.DiscountPercent, IsActive = req.IsActive };
        _db.QuantityDiscountTiers.Add(tier);
        await _db.SaveChangesAsync();
        return Ok(new QuantityDiscountTierDto(tier.Id, tier.MinQty, tier.DiscountPercent, tier.IsActive));
    }

    [Authorize(Policy = "AdminManage")]
    [HttpPut("{id:int}")]
    public async Task<IActionResult> Update(int id, UpsertQuantityDiscountTierRequest req)
    {
        if (req.MinQty < 1) return BadRequest(new { message = "Minimum quantity must be at least 1." });
        if (req.DiscountPercent <= 0 || req.DiscountPercent > 100)
            return BadRequest(new { message = "Discount percent must be between 0 and 100." });

        var tier = await _db.QuantityDiscountTiers.FindAsync(id);
        if (tier is null) return NotFound();
        tier.MinQty = req.MinQty; tier.DiscountPercent = req.DiscountPercent; tier.IsActive = req.IsActive;
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [Authorize(Policy = "AdminManage")]
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var tier = await _db.QuantityDiscountTiers.FindAsync(id);
        if (tier is null) return NotFound();
        _db.QuantityDiscountTiers.Remove(tier);
        await _db.SaveChangesAsync();
        return NoContent();
    }
}
