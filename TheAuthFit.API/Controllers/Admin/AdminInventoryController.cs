using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers.Admin;

[ApiController]
[Route("api/admin/inventory")]
[Authorize(Policy = "AdminOnly")]
public class AdminInventoryController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public AdminInventoryController(ApplicationDbContext db) => _db = db;

    /// <summary>Variants at or below reorder level - the admin dashboard's "low stock" widget.</summary>
    [HttpGet("low-stock")]
    public async Task<IActionResult> LowStock()
    {
        var items = await _db.ProductVariants.Include(v => v.Product)
            .Where(v => v.StockQty <= v.ReorderLevel && v.IsActive)
            .Select(v => new { v.Id, ProductName = v.Product!.Name, v.VariantSku, v.StockQty, v.ReorderLevel })
            .ToListAsync();
        return Ok(items);
    }

    /// <summary>Adjust stock and record the movement (PURCHASE_ORDER, SALE, RETURN, ADJUSTMENT).</summary>
    [HttpPost("adjust")]
    public async Task<IActionResult> Adjust(InventoryAdjustmentRequest req)
    {
        var variant = await _db.ProductVariants.FindAsync(req.VariantId);
        if (variant is null) return NotFound();

        variant.StockQty += req.ChangeQty;
        _db.InventoryTransactions.Add(new InventoryTransaction
        {
            VariantId = req.VariantId,
            ChangeQty = req.ChangeQty,
            Reason = req.Reason,
            ReferenceId = req.ReferenceId,
            CreatedBy = User.Identity?.Name
        });

        await _db.SaveChangesAsync();
        return Ok(new { variant.Id, variant.StockQty });
    }

    [HttpGet("history/{variantId}")]
    public async Task<IActionResult> History(Guid variantId)
    {
        var history = await _db.InventoryTransactions
            .Where(t => t.VariantId == variantId)
            .OrderByDescending(t => t.CreatedAt)
            .ToListAsync();
        return Ok(history);
    }
}
