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
    public async Task<IActionResult> List() =>
        Ok(await _db.Coupons.OrderByDescending(c => c.Id).ToListAsync());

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
