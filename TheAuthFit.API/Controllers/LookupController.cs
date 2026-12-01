using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Controllers;

/// <summary>Read-only master data for the public storefront (size/color filters, brand/category nav, country codes).</summary>
[ApiController]
[Route("api/lookup")]
public class LookupController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public LookupController(ApplicationDbContext db) => _db = db;

    [HttpGet("sizes")]
    public async Task<IActionResult> Sizes() =>
        Ok(await _db.LookupValues.Include(v => v.LookupType)
            .Where(v => v.LookupType!.Code == "SIZE" && v.IsActive)
            .OrderBy(v => v.SortOrder)
            .Select(v => new LookupValueDto(v.Id, v.Code, v.Label, v.SortOrder, v.IsActive, v.SwatchHex))
            .ToListAsync());

    [HttpGet("colors")]
    public async Task<IActionResult> Colors() =>
        Ok(await _db.LookupValues.Include(v => v.LookupType)
            .Where(v => v.LookupType!.Code == "COLOR" && v.IsActive)
            .OrderBy(v => v.SortOrder)
            .Select(v => new LookupValueDto(v.Id, v.Code, v.Label, v.SortOrder, v.IsActive, v.SwatchHex))
            .ToListAsync());

    [HttpGet("categories")]
    public async Task<IActionResult> Categories() =>
        Ok(await _db.Categories.Where(c => c.IsActive).ToListAsync());

    [HttpGet("brands")]
    public async Task<IActionResult> Brands() =>
        Ok(await _db.Brands.Where(b => b.IsActive).ToListAsync());

    /// <summary>Country + dial-code list for the phone input (only India is seeded today - see 002_seed.sql).</summary>
    [HttpGet("countries")]
    public async Task<IActionResult> Countries() =>
        Ok(await _db.Countries.Where(c => c.IsActive).OrderBy(c => c.SortOrder)
            .Select(c => new CountryDto(c.Id, c.IsoCode, c.Name, c.DialCode, c.FlagEmoji))
            .ToListAsync());
}
