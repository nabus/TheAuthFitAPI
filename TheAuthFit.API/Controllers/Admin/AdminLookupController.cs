using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Master data: sizes, colors (with a swatch hex for the color-chip picker), brands,
/// categories (Men/Women/Kids/Accessories, extensible). Public read-only equivalents are
/// exposed via /api/lookup for populating storefront filters/dropdowns.
/// </summary>
[ApiController]
[Route("api/admin/lookup")]
[Authorize(Policy = "AdminOnly")]
public class AdminLookupController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public AdminLookupController(ApplicationDbContext db) => _db = db;

    [HttpGet("types/{typeCode}/values")]
    public async Task<IActionResult> GetValues(string typeCode)
    {
        var values = await _db.LookupValues.Include(v => v.LookupType)
            .Where(v => v.LookupType!.Code == typeCode)
            .OrderBy(v => v.SortOrder)
            .Select(v => new LookupValueDto(v.Id, v.Code, v.Label, v.SortOrder, v.IsActive, v.SwatchHex))
            .ToListAsync();
        return Ok(values);
    }

    [HttpPost("values")]
    public async Task<IActionResult> AddValue(UpsertLookupValueRequest req)
    {
        var type = await _db.LookupTypes.FirstOrDefaultAsync(t => t.Code == req.TypeCode);
        if (type is null) return BadRequest("Unknown lookup type code.");

        var value = new LookupValue
        {
            LookupTypeId = type.Id, Code = req.Code, Label = req.Label,
            SortOrder = req.SortOrder, SwatchHex = req.SwatchHex
        };
        _db.LookupValues.Add(value);
        await _db.SaveChangesAsync();
        return Ok(value);
    }

    [HttpPatch("values/{id}/active")]
    public async Task<IActionResult> SetActive(int id, [FromQuery] bool isActive)
    {
        var value = await _db.LookupValues.FindAsync(id);
        if (value is null) return NotFound();
        value.IsActive = isActive;
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [HttpGet("brands")]
    public async Task<IActionResult> Brands() => Ok(await _db.Brands.ToListAsync());

    [HttpPost("brands")]
    public async Task<IActionResult> AddBrand([FromBody] string name)
    {
        var brand = new Brand { Name = name };
        _db.Brands.Add(brand);
        await _db.SaveChangesAsync();
        return Ok(brand);
    }

    [HttpGet("categories")]
    public async Task<IActionResult> Categories() => Ok(await _db.Categories.ToListAsync());

    [HttpPost("categories")]
    public async Task<IActionResult> AddCategory([FromBody] Category category)
    {
        _db.Categories.Add(category);
        await _db.SaveChangesAsync();
        return Ok(category);
    }
}
