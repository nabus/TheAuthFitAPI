using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers.Admin;

[ApiController]
[Route("api/admin/inventory")]
[Authorize(Policy = "AdminOnly")]
public class AdminInventoryController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly INotificationService _notifications;
    public AdminInventoryController(ApplicationDbContext db, INotificationService notifications)
    {
        _db = db; _notifications = notifications;
    }

    /// <summary>Variants at or below reorder level - the admin dashboard's "low stock" widget.</summary>
    [HttpGet("low-stock")]
    public async Task<IActionResult> LowStock([FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = _db.ProductVariants.Include(v => v.Product)
            .Where(v => v.StockQty <= v.ReorderLevel && v.IsActive);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(v => v.Product!.Name.ToLower().Contains(term) || v.VariantSku.ToLower().Contains(term));
        }

        var totalCount = await query.CountAsync();
        var items = await query.OrderBy(v => v.StockQty)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(v => new { v.Id, ProductName = v.Product!.Name, v.VariantSku, v.StockQty, v.ReorderLevel })
            .ToListAsync();

        return Ok(new { items, totalCount, page, pageSize });
    }

    /// <summary>Adjust stock and record the movement (PURCHASE_ORDER, SALE, RETURN, ADJUSTMENT).
    /// Restricted to SUPERADMIN/ADMIN (AdminManage) - a SUPPORT-role admin can still see this
    /// screen (AdminOnly on the controller covers GET) but can't change stock levels.</summary>
    [Authorize(Policy = "AdminManage")]
    [HttpPost("adjust")]
    public async Task<IActionResult> Adjust(InventoryAdjustmentRequest req)
    {
        var variant = await _db.ProductVariants.FindAsync(req.VariantId);
        if (variant is null) return NotFound();

        var wasOutOfStock = variant.StockQty <= 0;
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

        if (wasOutOfStock && variant.StockQty > 0)
            await _notifications.NotifyBackInStockAsync(variant.Id);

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
