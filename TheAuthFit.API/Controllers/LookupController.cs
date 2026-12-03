using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>Read-only master data for the public storefront (size/color filters, brand/category nav, country codes).</summary>
[ApiController]
[Route("api/lookup")]
public class LookupController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IShiprocketService _shiprocket;
    private readonly IPincodeLookupService _pincodeLookup;
    private readonly ILogger<LookupController> _logger;
    public LookupController(ApplicationDbContext db, IShiprocketService shiprocket, IPincodeLookupService pincodeLookup, ILogger<LookupController> logger)
    {
        _db = db;
        _shiprocket = shiprocket;
        _pincodeLookup = pincodeLookup;
        _logger = logger;
    }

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

    /// <summary>
    /// Checks whether Shiprocket can deliver to a given 6-digit pincode - powers the "Check
    /// delivery" box on the product detail page. No auth required, read-only.
    /// </summary>
    [HttpGet("pincode-serviceability")]
    public async Task<IActionResult> PincodeServiceability([FromQuery] string pincode)
    {
        pincode = (pincode ?? "").Trim();
        if (pincode.Length != 6 || !pincode.All(char.IsDigit))
            return BadRequest(new { message = "Enter a valid 6-digit pincode." });

        // Started together so the (usually-slower) Shiprocket call and the location lookup
        // run concurrently rather than one after the other.
        var serviceabilityTask = _shiprocket.CheckServiceabilityAsync(pincode);
        var locationTask = _pincodeLookup.GetLocationAsync(pincode);

        PincodeServiceabilityResult result;
        try
        {
            result = await serviceabilityTask;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Pincode serviceability check failed for {Pincode}", pincode);
            return StatusCode(502, new { message = "Could not check delivery for this pincode right now. Please try again." });
        }

        // GetLocationAsync never throws - any failure there (bad pincode, lookup unreachable)
        // already resolves to null internally, so it can't fail the request on its own.
        var location = await locationTask;
        return Ok(new PincodeCheckResultDto(result.Serviceable, result.EstimatedDelivery, result.CodAvailable, location?.City, location?.District, location?.State));
    }
}
