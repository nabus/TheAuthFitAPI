using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Public flag evaluation/conversion endpoints - no [Authorize], same "open to any storefront
/// visitor" pattern as NewsletterController/ContactController. A subject is either the logged-in
/// user's id (read from JWT claims if a valid token was sent, even without [Authorize] forcing
/// it - see ResolveSubjectKey) or a client-generated anonymous id, mirroring CartController's
/// own "client generates it, server never invents one" SessionId convention.
/// </summary>
[ApiController]
[Route("api/feature-flags")]
public class FeatureFlagsController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public FeatureFlagsController(ApplicationDbContext db) { _db = db; }

    /// <summary>Authenticated user's id if a valid JWT was sent (works even on an anonymous
    /// endpoint - ASP.NET still populates User.Identity from a valid bearer token whether or not
    /// [Authorize] is present), else the caller-supplied anonymous id. Returns null if neither is
    /// available, which callers treat as "can't evaluate, no stable identity yet".</summary>
    private string? ResolveSubjectKey(string? anonymousId)
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            var userId = User.FindFirst("sub")?.Value ?? User.FindFirst("userId")?.Value
                ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            if (!string.IsNullOrWhiteSpace(userId)) return $"user:{userId}";
        }
        return string.IsNullOrWhiteSpace(anonymousId) ? null : $"anon:{anonymousId.Trim()}";
    }

    /// <summary>Deterministic hash-bucketing: SHA256("{flagKey}:{subjectKey}") mod the sum of
    /// weights picks a point on the [0, totalWeight) number line, walked through cumulative
    /// weights to land on a variant. Same flag+subject always hashes to the same bucket, which is
    /// what makes a *first-time* evaluation reproducible - the actual stickiness across weight
    /// changes comes from persisting the FeatureFlagAssignment row once chosen, not from this
    /// function alone.</summary>
    public static string PickVariant(string flagKey, string subjectKey, string[] variants, int[] weights)
    {
        var totalWeight = weights.Sum();
        if (totalWeight <= 0 || variants.Length == 0) return variants.FirstOrDefault() ?? "control";

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{flagKey}:{subjectKey}"));
        // Take the first 8 bytes as an unsigned 64-bit value for the modulo.
        ulong hashValue = BitConverter.ToUInt64(hashBytes, 0);
        var bucket = (int)(hashValue % (ulong)totalWeight);

        var cumulative = 0;
        for (var i = 0; i < variants.Length; i++)
        {
            cumulative += weights[i];
            if (bucket < cumulative) return variants[i];
        }
        return variants[^1];
    }

    private static (string[] variants, int[] weights) ParseVariants(FeatureFlag flag)
    {
        var variants = flag.Variants.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var weights = flag.Weights.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(w => int.TryParse(w, out var n) ? n : 0).ToArray();
        // Defensive: a malformed/edited Weights string shorter than Variants falls back to equal
        // weighting rather than throwing on a mismatched array length.
        if (weights.Length != variants.Length) weights = variants.Select(_ => 1).ToArray();
        return (variants, weights);
    }

    [HttpGet("evaluate/{key}")]
    public async Task<ActionResult<FeatureFlagEvaluationDto>> Evaluate(string key, [FromQuery] string? anonymousId = null)
    {
        var flag = await _db.FeatureFlags.FirstOrDefaultAsync(f => f.Key == key);
        if (flag is null) return Ok(new FeatureFlagEvaluationDto(key, "control", false));

        var (variants, weights) = ParseVariants(flag);
        if (!flag.Enabled)
            return Ok(new FeatureFlagEvaluationDto(key, variants.FirstOrDefault() ?? "control", false));

        var subjectKey = ResolveSubjectKey(anonymousId);
        if (subjectKey is null)
            // No stable identity to bucket on yet (no JWT, no anonymousId supplied) - give back
            // a deterministic-but-unpersisted pick so the UI still has something to render.
            return Ok(new FeatureFlagEvaluationDto(key, PickVariant(key, Guid.NewGuid().ToString(), variants, weights), true));

        var existing = await _db.FeatureFlagAssignments
            .FirstOrDefaultAsync(a => a.FlagId == flag.Id && a.SubjectKey == subjectKey);
        string variant;
        if (existing != null)
        {
            variant = existing.Variant;
        }
        else
        {
            variant = PickVariant(key, subjectKey, variants, weights);
            _db.FeatureFlagAssignments.Add(new FeatureFlagAssignment { FlagId = flag.Id, SubjectKey = subjectKey, Variant = variant });
        }
        _db.FeatureFlagEvents.Add(new FeatureFlagEvent { FlagId = flag.Id, SubjectKey = subjectKey, Variant = variant, EventType = "EXPOSURE" });
        await _db.SaveChangesAsync();
        return Ok(new FeatureFlagEvaluationDto(key, variant, true));
    }

    /// <summary>Records a conversion against the subject's existing assignment, if any. Silently
    /// no-ops (still 200s) when the subject was never assigned a variant - a conversion recorded
    /// before an exposure usually means the frontend called this out of order, and failing loudly
    /// here would just be noise for something that can't corrupt the stats either way.</summary>
    [HttpPost("convert")]
    public async Task<IActionResult> Convert(FeatureFlagConvertRequest req)
    {
        var flag = await _db.FeatureFlags.FirstOrDefaultAsync(f => f.Key == req.Key);
        if (flag is null) return Ok();

        var subjectKey = ResolveSubjectKey(req.AnonymousId);
        if (subjectKey is null) return Ok();

        var assignment = await _db.FeatureFlagAssignments
            .FirstOrDefaultAsync(a => a.FlagId == flag.Id && a.SubjectKey == subjectKey);
        if (assignment is null) return Ok();

        _db.FeatureFlagEvents.Add(new FeatureFlagEvent { FlagId = flag.Id, SubjectKey = subjectKey, Variant = assignment.Variant, EventType = "CONVERSION" });
        await _db.SaveChangesAsync();
        return Ok();
    }
}
