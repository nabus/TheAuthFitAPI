using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Controllers;

/// <summary>Public: active "buy more, save more" tiers, for the cart/shop page's promo banner
/// ("Buy 3+, save 5%!"). The actual discount is computed server-side by OrdersController's
/// ComputePricing - this is read-only, display-only data.</summary>
[ApiController]
[Route("api/quantity-discounts")]
public class QuantityDiscountsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public QuantityDiscountsController(ApplicationDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var tiers = await _db.QuantityDiscountTiers.Where(t => t.IsActive)
            .OrderBy(t => t.MinQty)
            .Select(t => new QuantityDiscountTierDto(t.Id, t.MinQty, t.DiscountPercent, t.IsActive))
            .ToListAsync();
        return Ok(tiers);
    }
}
