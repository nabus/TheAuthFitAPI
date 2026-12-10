using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Admin CRUD for feature flags / A/B experiments, plus a read-only stats endpoint. Flags are
/// identified by Key (the string the frontend/evaluate call uses), not Id, so Key is unique and
/// immutable once referenced by code elsewhere - Update only lets Description/Enabled/Variants/
/// Weights change. Deleting a flag also removes its assignments and events (FK cascade is not
/// configured, so this is done explicitly) since a deleted flag's historical bucketing has no
/// further use once the experiment is scrapped.
/// </summary>
[ApiController]
[Route("api/admin/feature-flags")]
[Authorize(Policy = "AdminOnly")]
public class AdminFeatureFlagsController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public AdminFeatureFlagsController(ApplicationDbContext db) { _db = db; }

    [HttpGet]
    public async Task<IActionResult> List()
    {
        var items = await _db.FeatureFlags.OrderByDescending(f => f.UpdatedAt)
            .Select(f => new AdminFeatureFlagListItemDto(f.Id, f.Key, f.Description, f.Enabled, f.Variants, f.Weights, f.CreatedAt, f.UpdatedAt))
            .ToListAsync();
        return Ok(items);
    }

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Detail(Guid id)
    {
        var f = await _db.FeatureFlags.FindAsync(id);
        if (f is null) return NotFound();
        return Ok(ToDto(f));
    }

    [HttpPost]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Create(AdminSaveFeatureFlagRequest req)
    {
        var (valid, error) = Validate(req);
        if (!valid) return BadRequest(new { message = error });

        var key = req.Key.Trim();
        if (await _db.FeatureFlags.AnyAsync(f => f.Key == key))
            return BadRequest(new { message = "A flag with this key already exists." });

        var flag = new FeatureFlag
        {
            Key = key, Description = req.Description?.Trim(), Enabled = req.Enabled,
            Variants = req.Variants.Trim(), Weights = req.Weights.Trim()
        };
        _db.FeatureFlags.Add(flag);
        await _db.SaveChangesAsync();
        return Ok(ToDto(flag));
    }

    /// <summary>Key is never changed on update - it's the stable handle every /evaluate call and
    /// every existing assignment refers to, so letting it be edited would silently orphan
    /// in-flight experiments.</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Update(Guid id, AdminSaveFeatureFlagRequest req)
    {
        var flag = await _db.FeatureFlags.FindAsync(id);
        if (flag is null) return NotFound();

        var (valid, error) = Validate(req);
        if (!valid) return BadRequest(new { message = error });

        flag.Description = req.Description?.Trim();
        flag.Enabled = req.Enabled;
        flag.Variants = req.Variants.Trim();
        flag.Weights = req.Weights.Trim();
        flag.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(ToDto(flag));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Delete(Guid id)
    {
        var flag = await _db.FeatureFlags.FindAsync(id);
        if (flag is null) return NotFound();

        var assignments = _db.FeatureFlagAssignments.Where(a => a.FlagId == id);
        var events = _db.FeatureFlagEvents.Where(e => e.FlagId == id);
        _db.FeatureFlagAssignments.RemoveRange(assignments);
        _db.FeatureFlagEvents.RemoveRange(events);
        _db.FeatureFlags.Remove(flag);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Per-variant counts: Assignments (how many subjects landed in this bucket),
    /// Exposures/Conversions (event counts), ConversionRate = Conversions/Exposures (0 when there
    /// have been no exposures yet, not NaN or an exception).</summary>
    [HttpGet("{id:guid}/stats")]
    public async Task<IActionResult> Stats(Guid id)
    {
        var flag = await _db.FeatureFlags.FindAsync(id);
        if (flag is null) return NotFound();

        var variants = flag.Variants.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var assignmentCounts = await _db.FeatureFlagAssignments.Where(a => a.FlagId == id)
            .GroupBy(a => a.Variant).Select(g => new { Variant = g.Key, Count = g.Count() }).ToListAsync();
        var exposureCounts = await _db.FeatureFlagEvents.Where(e => e.FlagId == id && e.EventType == "EXPOSURE")
            .GroupBy(e => e.Variant).Select(g => new { Variant = g.Key, Count = g.Count() }).ToListAsync();
        var conversionCounts = await _db.FeatureFlagEvents.Where(e => e.FlagId == id && e.EventType == "CONVERSION")
            .GroupBy(e => e.Variant).Select(g => new { Variant = g.Key, Count = g.Count() }).ToListAsync();

        var stats = variants.Select(v =>
        {
            var assignments = assignmentCounts.FirstOrDefault(a => a.Variant == v)?.Count ?? 0;
            var exposures = exposureCounts.FirstOrDefault(e => e.Variant == v)?.Count ?? 0;
            var conversions = conversionCounts.FirstOrDefault(c => c.Variant == v)?.Count ?? 0;
            var rate = exposures > 0 ? (double)conversions / exposures : 0;
            return new FeatureFlagVariantStatDto(v, assignments, exposures, conversions, rate);
        }).ToList();

        return Ok(new AdminFeatureFlagStatsDto(flag.Id, flag.Key, stats));
    }

    private static (bool valid, string? error) Validate(AdminSaveFeatureFlagRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Key)) return (false, "A key is required.");
        if (string.IsNullOrWhiteSpace(req.Variants)) return (false, "At least one variant is required.");

        var variants = req.Variants.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (variants.Length == 0) return (false, "At least one variant is required.");

        var weights = req.Weights.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (weights.Length != variants.Length) return (false, "Weights must have the same number of entries as variants.");
        if (weights.Any(w => !int.TryParse(w, out var n) || n < 0)) return (false, "Weights must be non-negative whole numbers.");
        if (weights.Sum(w => int.Parse(w)) <= 0) return (false, "At least one weight must be greater than zero.");

        return (true, null);
    }

    private static AdminFeatureFlagListItemDto ToDto(FeatureFlag f) => new(
        f.Id, f.Key, f.Description, f.Enabled, f.Variants, f.Weights, f.CreatedAt, f.UpdatedAt);
}
