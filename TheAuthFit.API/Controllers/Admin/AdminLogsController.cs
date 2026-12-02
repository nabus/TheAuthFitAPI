using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Read-only view of app_error_logs - the table Logging/DatabaseLoggerProvider writes to
/// automatically from every existing _logger.LogWarning/LogError/LogCritical call throughout the
/// API, plus anything GlobalExceptionMiddleware catches. Lets admins see what's been going wrong
/// without needing server/console access.
/// </summary>
[ApiController]
[Route("api/admin/logs")]
[Authorize(Policy = "AdminOnly")]
public class AdminLogsController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public AdminLogsController(ApplicationDbContext db)
    {
        _db = db;
    }

    /// <summary>Paged list, newest first. level is an exact-match filter ("Warning"/"Error"/
    /// "Critical"); search matches message, category, or exception type.</summary>
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? level, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        var query = _db.AppErrorLogs.AsQueryable();

        if (!string.IsNullOrWhiteSpace(level))
            query = query.Where(l => l.Level == level);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(l =>
                EF.Functions.ILike(l.Message, $"%{term}%") ||
                EF.Functions.ILike(l.Category, $"%{term}%") ||
                (l.ExceptionType != null && EF.Functions.ILike(l.ExceptionType, $"%{term}%")));
        }

        var totalCount = await query.CountAsync();
        var results = await query.OrderByDescending(l => l.OccurredAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(l => new AppLogListItemDto(l.Id, l.OccurredAt, l.Level, l.Category, l.Message,
                l.ExceptionType, l.RequestMethod, l.RequestPath))
            .ToListAsync();

        return Ok(new { items = results, totalCount, page, pageSize });
    }

    /// <summary>Full detail for one entry, including the stack trace omitted from the list.</summary>
    [HttpGet("{id:long}")]
    public async Task<IActionResult> Detail(long id)
    {
        var log = await _db.AppErrorLogs.FindAsync(id);
        if (log is null) return NotFound();

        return Ok(new AppLogDetailDto(log.Id, log.OccurredAt, log.Level, log.Category, log.Message,
            log.ExceptionType, log.StackTrace, log.RequestMethod, log.RequestPath));
    }

    /// <summary>
    /// Destructive bulk delete, so it's gated to the stricter AdminManage policy (same as other
    /// irreversible admin actions). With no olderThanDays, clears everything; otherwise only
    /// entries older than that many days, for routine pruning.
    /// </summary>
    [HttpDelete]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> Clear([FromQuery] int? olderThanDays)
    {
        var query = _db.AppErrorLogs.AsQueryable();
        if (olderThanDays is int days)
        {
            var cutoff = DateTime.UtcNow.AddDays(-days);
            query = query.Where(l => l.OccurredAt < cutoff);
        }

        var deleted = await query.ExecuteDeleteAsync();
        return Ok(new { deleted });
    }
}
