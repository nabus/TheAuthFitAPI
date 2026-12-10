using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;

namespace TheAuthFit.API.Services;

/// <summary>
/// Runs for the lifetime of the API process, waking up hourly to check whether it's time to
/// send today's low-stock digest - once a day, at LowStockDigest:SendHourUtc (default 6am UTC),
/// and only if there's at least one active variant at or below its ReorderLevel (same
/// condition AdminInventoryController's "low stock" widget already uses - see LowStock()).
/// The "already sent today" guard is in-memory only (not persisted), so a restart right at the
/// send hour could in theory produce a second email that day - an acceptable rare duplicate
/// for a digest, not worth a database column to prevent.
/// </summary>
public class LowStockDigestService : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromHours(1);
    private DateOnly? _lastSentDate;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<LowStockDigestService> _logger;

    public LowStockDigestService(IServiceScopeFactory scopeFactory, IConfiguration config, ILogger<LowStockDigestService> logger)
    {
        _scopeFactory = scopeFactory;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (TaskCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await SendIfDue(stoppingToken); }
            catch (Exception ex) { _logger.LogError(ex, "LowStockDigestService pass failed"); }

            try { await Task.Delay(PollInterval, stoppingToken); } catch (TaskCanceledException) { break; }
        }
    }

    private async Task SendIfDue(CancellationToken ct)
    {
        if (!_config.GetValue<bool>("LowStockDigest:Enabled", true)) return;

        var sendHourUtc = _config.GetValue<int>("LowStockDigest:SendHourUtc", 6);
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(now);
        if (now.Hour != sendHourUtc || _lastSentDate == today) return;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();

        var lowStock = await db.ProductVariants.Include(v => v.Product)
            .Where(v => v.StockQty <= v.ReorderLevel && v.IsActive && v.Product!.IsActive)
            .OrderBy(v => v.StockQty)
            .Select(v => new { ProductName = v.Product!.Name, v.VariantSku, v.StockQty, v.ReorderLevel })
            .ToListAsync(ct);

        // Nothing to report - still mark today as "handled" so this doesn't re-check every
        // hour for the rest of the day, but don't send an empty, pointless email.
        _lastSentDate = today;
        if (lowStock.Count == 0) return;

        var recipient = _config["LowStockDigest:RecipientEmail"]
            ?? _config["Contact:ToAddress"]
            ?? _config["Business:SupportEmail"];
        if (string.IsNullOrWhiteSpace(recipient))
        {
            _logger.LogWarning("LowStockDigestService: {Count} item(s) low on stock, but no recipient email is configured", lowStock.Count);
            return;
        }

        var rows = string.Join("\n", lowStock.Select(v =>
            $"- {v.ProductName} ({v.VariantSku}): {v.StockQty} left (reorder level {v.ReorderLevel})"));
        var subject = $"Low stock alert: {lowStock.Count} variant{(lowStock.Count == 1 ? "" : "s")} need restocking";
        var body = $"The following variants are at or below their reorder level:\n\n{rows}\n\n" +
                   "Restock these from the admin Inventory page.";

        await notifications.SendEmailAsync(recipient, subject, body);
        _logger.LogInformation("LowStockDigestService sent a digest for {Count} low-stock variant(s)", lowStock.Count);
    }
}
