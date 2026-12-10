using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Everything the admin dashboard landing page needs in one call: revenue/order totals for a
/// trailing window, a day-by-day series for the sales chart, the top-selling products, and a
/// status breakdown for the funnel. "Revenue" everywhere here means paid orders only
/// (PaymentStatus == SUCCESS) - a still-pending or failed order shouldn't count toward sales.
/// Open to any logged-in admin, including SUPPORT - this is read-only reporting, not one of
/// the sensitive write actions gated behind "AdminManage".
/// </summary>
[ApiController]
[Route("api/admin/dashboard")]
[Authorize(Policy = "AdminOnly")]
public class AdminDashboardController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IDashboardPdfService _pdf;
    public AdminDashboardController(ApplicationDbContext db, IDashboardPdfService pdf)
    {
        _db = db;
        _pdf = pdf;
    }

    /// <summary>
    /// Either pass "days" (trailing window ending today - the default, used by the preset
    /// dropdown options) or both "from"/"to" (an explicit custom range, used by the dashboard's
    /// date-range picker). When both are given they win over "days" entirely. A backwards range
    /// (to before from) is swapped rather than rejected, and the span is capped at ~2 years so a
    /// mistyped or huge range can't make this endpoint scan the whole orders table.
    /// </summary>
    [HttpGet("summary")]
    public async Task<IActionResult> Summary([FromQuery] int days = 30, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null)
    {
        var (since, until) = ResolveRange(days, from, to);
        var summary = await BuildSummary(since, until);
        return Ok(summary);
    }

    /// <summary>Same data as Summary, same "days" or "from"/"to" contract, rendered as a PDF
    /// report instead of JSON - for an admin to download and share/archive.</summary>
    [HttpGet("export-pdf")]
    public async Task<IActionResult> ExportPdf([FromQuery] int days = 30, [FromQuery] DateTime? from = null, [FromQuery] DateTime? to = null)
    {
        var (since, until) = ResolveRange(days, from, to);
        var summary = await BuildSummary(since, until);
        var pdf = _pdf.GenerateReport(summary, since, until);
        return File(pdf, "application/pdf", $"dashboard-report-{since:yyyyMMdd}-{until:yyyyMMdd}.pdf");
    }

    private static (DateTime Since, DateTime Until) ResolveRange(int days, DateTime? from, DateTime? to)
    {
        DateTime since, until;
        if (from.HasValue && to.HasValue)
        {
            // Query-string-bound DateTimes come in as Kind=Unspecified, but PlacedAt is a
            // "timestamp with time zone" column - Npgsql refuses to compare an Unspecified
            // DateTime against that type, so it has to be stamped as UTC explicitly (the date
            // picker only sends a calendar date anyway, no real timezone to preserve).
            since = DateTime.SpecifyKind(from.Value.Date, DateTimeKind.Utc);
            until = DateTime.SpecifyKind(to.Value.Date, DateTimeKind.Utc);
            if (until < since) (since, until) = (until, since);
            if ((until - since).Days > 730) since = until.AddDays(-730);
        }
        else
        {
            days = Math.Clamp(days, 1, 365);
            until = DateTime.UtcNow.Date;
            since = until.AddDays(-(days - 1));
        }
        return (since, until);
    }

    private async Task<DashboardSummaryDto> BuildSummary(DateTime since, DateTime until)
    {
        // PlacedAt is a timestamp, not a date - "until" the whole day needs an exclusive bound
        // one day past it, or orders placed later that same day would be missed.
        var untilExclusive = until.AddDays(1);

        var paidOrders = await _db.Orders
            .Where(o => o.PaymentStatus == "SUCCESS" && o.PlacedAt >= since && o.PlacedAt < untilExclusive)
            .Select(o => new { o.Id, o.UserId, o.PlacedAt, o.TotalAmount })
            .ToListAsync();

        var totalRevenue = paidOrders.Sum(o => o.TotalAmount);
        var orderCount = paidOrders.Count;
        var avgOrderValue = orderCount == 0 ? 0 : totalRevenue / orderCount;

        // Build a dense day-by-day series (every day in the window, even ones with zero
        // orders) so the chart doesn't show misleading gaps as if those days had sales.
        var byDay = paidOrders
            .GroupBy(o => o.PlacedAt.Date)
            .ToDictionary(g => g.Key, g => new { Revenue = g.Sum(x => x.TotalAmount), Orders = g.Count() });

        var daily = new List<DailySalesPointDto>();
        for (var d = since; d <= until; d = d.AddDays(1))
        {
            byDay.TryGetValue(d, out var point);
            daily.Add(new DailySalesPointDto(d, point?.Revenue ?? 0, point?.Orders ?? 0));
        }

        // Top products by units sold (paid orders only, same window) - joins through
        // OrderItems -> ProductVariants to get back to a product name, since OrderItem only
        // snapshots the name at time of purchase (kept here for resilience against a renamed
        // or deleted product, but variant-based grouping is more accurate for "same product,
        // different size/color" rollups).
        // Grouped into an anonymous type first, not straight into TopProductDto - Npgsql's EF
        // provider can't translate a GroupBy().Select() that constructs a record (with a
        // positional constructor) directly, so the projection has to be an anonymous type the
        // provider CAN turn into SQL, then mapped to the DTO afterwards in memory.
        var topProducts = (await _db.OrderItems
                .Where(i => i.Order!.PaymentStatus == "SUCCESS" && i.Order.PlacedAt >= since && i.Order.PlacedAt < untilExclusive)
                .GroupBy(i => i.ProductNameSnapshot)
                .Select(g => new { ProductName = g.Key, UnitsSold = g.Sum(x => x.Quantity), Revenue = g.Sum(x => x.LineTotal) })
                .OrderByDescending(x => x.UnitsSold)
                .Take(5)
                .ToListAsync())
            .Select(x => new TopProductDto(x.ProductName, x.UnitsSold, x.Revenue))
            .ToList();

        // Status breakdown over the same window, across ALL orders (not just paid) so a spike
        // in PENDING_PAYMENT or CANCELLED is visible too, not just the paid-order revenue side.
        // Same anonymous-type-first fix as topProducts above - a GroupBy().Select() that builds
        // OrderStatusCountDto directly doesn't translate either.
        var statusBreakdown = (await _db.Orders
                .Where(o => o.PlacedAt >= since && o.PlacedAt < untilExclusive)
                .GroupBy(o => o.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Count)
                .ToListAsync())
            .Select(x => new OrderStatusCountDto(x.Status, x.Count))
            .ToList();

        // Guest vs signed-in: there's no literal anonymous checkout here (every order needs an
        // OTP-verified AppUser - see AuthController.VerifyOtp), so "guest" is approximated as
        // an order that's (a) that account's very first order ever (any status, not just this
        // window) and (b) the account never went on to set a password - i.e. someone who
        // verified by OTP, bought once, and never "signed up" with a password. Anyone on their
        // second-plus order, or who did set a password, counts as signed-in. Both checks run
        // across ALL orders/users (not just this window) since a user's first-ever order can
        // fall outside it.
        var userIds = paidOrders.Select(o => o.UserId).Distinct().ToList();
        var firstOrderIds = (await _db.Orders
                .Where(o => userIds.Contains(o.UserId))
                .GroupBy(o => o.UserId)
                .Select(g => g.OrderBy(o => o.PlacedAt).Select(o => o.Id).First())
                .ToListAsync())
            .ToHashSet();
        var passwordlessUserIds = (await _db.Users
                .Where(u => userIds.Contains(u.Id) && u.PasswordHash == null)
                .Select(u => u.Id)
                .ToListAsync())
            .ToHashSet();

        var guestOrders = paidOrders.Where(o => firstOrderIds.Contains(o.Id) && passwordlessUserIds.Contains(o.UserId)).ToList();
        var guestCount = guestOrders.Count;
        var guestRevenue = guestOrders.Sum(o => o.TotalAmount);
        var signedInCount = orderCount - guestCount;
        var signedInRevenue = totalRevenue - guestRevenue;
        var checkoutMix = new GuestVsSignedInDto(
            guestCount, guestRevenue, guestCount == 0 ? 0 : guestRevenue / guestCount,
            signedInCount, signedInRevenue, signedInCount == 0 ? 0 : signedInRevenue / signedInCount);

        var daysCount = (until - since).Days + 1;
        return new DashboardSummaryDto(daysCount, totalRevenue, orderCount, avgOrderValue, daily, topProducts, statusBreakdown, checkoutMix);
    }
}
