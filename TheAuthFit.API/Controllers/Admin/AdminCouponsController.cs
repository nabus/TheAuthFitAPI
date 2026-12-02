using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers.Admin;

[ApiController]
[Route("api/admin/coupons")]
[Authorize(Policy = "AdminOnly")]
public class AdminCouponsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public AdminCouponsController(ApplicationDbContext db) => _db = db;

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] bool? isActive, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = _db.Coupons.AsQueryable();
        if (isActive.HasValue) query = query.Where(c => c.IsActive == isActive.Value);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(c => c.Code.ToLower().Contains(term)
                || (c.Description != null && c.Description.ToLower().Contains(term)));
        }

        var totalCount = await query.CountAsync();
        var items = await query.OrderByDescending(c => c.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        return Ok(new { items, totalCount, page, pageSize });
    }

    [Authorize(Policy = "AdminManage")]
    [HttpPost]
    public async Task<IActionResult> Create(UpsertCouponRequest req)
    {
        var coupon = new Coupon
        {
            Code = req.Code.ToUpperInvariant(), Description = req.Description,
            DiscountType = req.DiscountType, DiscountValue = req.DiscountValue,
            MaxDiscountAmount = req.MaxDiscountAmount, MinOrderAmount = req.MinOrderAmount,
            UsageLimitTotal = req.UsageLimitTotal, UsageLimitPerUser = req.UsageLimitPerUser,
            ValidFrom = req.ValidFrom, ValidTo = req.ValidTo, IsActive = req.IsActive
        };
        _db.Coupons.Add(coupon);
        await _db.SaveChangesAsync();
        return CreatedAtAction(nameof(List), new { id = coupon.Id }, coupon);
    }

    [Authorize(Policy = "AdminManage")]
    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, UpsertCouponRequest req)
    {
        var coupon = await _db.Coupons.FindAsync(id);
        if (coupon is null) return NotFound();

        coupon.Code = req.Code.ToUpperInvariant(); coupon.Description = req.Description;
        coupon.DiscountType = req.DiscountType; coupon.DiscountValue = req.DiscountValue;
        coupon.MaxDiscountAmount = req.MaxDiscountAmount; coupon.MinOrderAmount = req.MinOrderAmount;
        coupon.UsageLimitTotal = req.UsageLimitTotal; coupon.UsageLimitPerUser = req.UsageLimitPerUser;
        coupon.ValidFrom = req.ValidFrom; coupon.ValidTo = req.ValidTo; coupon.IsActive = req.IsActive;

        await _db.SaveChangesAsync();
        return NoContent();
    }

    [Authorize(Policy = "AdminManage")]
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var coupon = await _db.Coupons.FindAsync(id);
        if (coupon is null) return NotFound();
        _db.Coupons.Remove(coupon);
        await _db.SaveChangesAsync();
        return NoContent();
    }
}
