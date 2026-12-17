using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;

namespace TheAuthFit.API.Services;

/// <summary>
/// Runs for the lifetime of the API process, waking up periodically to email any cart that:
///  - is linked to a logged-in user (Cart.UserId set - see CartController.Link, called by the
///    frontend right after login; an anonymous session-only cart has no contact info and is
///    never a candidate here),
///  - hasn't been touched in at least AbandonmentThreshold,
///  - hasn't already gotten a reminder for its current contents (ReminderSentAt is null),
///  - still has items in it (an empty cart has nothing to remind about).
/// One reminder per cart, ever, until the cart changes again - CartController clears
/// ReminderSentAt back to null on every add/update/remove, so a shopper who comes back,
/// changes their mind, and leaves again becomes eligible for a fresh reminder.
/// </summary>
public class AbandonedCartReminderService : BackgroundService
{
    private static readonly TimeSpan AbandonmentThreshold = TimeSpan.FromHours(3);
    private static readonly TimeSpan PollInterval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<AbandonedCartReminderService> _logger;

    public AbandonedCartReminderService(IServiceScopeFactory scopeFactory, ILogger<AbandonedCartReminderService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Give the app a few minutes to finish starting up before the first pass.
        try { await Task.Delay(TimeSpan.FromMinutes(2), stoppingToken); } catch (TaskCanceledException) { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await SendDueReminders(stoppingToken); }
            catch (Exception ex) { _logger.LogError(ex, "AbandonedCartReminderService pass failed"); }

            try { await Task.Delay(PollInterval, stoppingToken); } catch (TaskCanceledException) { break; }
        }
    }

    private async Task SendDueReminders(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();

        var cutoff = DateTime.UtcNow - AbandonmentThreshold;
        var dueCarts = await db.Carts
            .Include(c => c.Items)
            .Where(c => c.UserId != null && c.ReminderSentAt == null && c.UpdatedAt <= cutoff && c.Items.Count > 0)
            .ToListAsync(ct);

        if (dueCarts.Count == 0) return;

        var userIds = dueCarts.Select(c => c.UserId!.Value).Distinct().ToList();
        var users = await db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u, ct);

        var sentCount = 0;
        foreach (var cart in dueCarts)
        {
            if (!users.TryGetValue(cart.UserId!.Value, out var user)) continue;
            // Opted out via the Notification preferences panel - leave ReminderSentAt untouched
            // (rather than marking it sent) so toggling the preference back on makes this cart
            // eligible again on the very next pass, with no need for the cart to change first.
            if (user.AbandonedCartEmailOptOut) continue;
            await notifications.SendAbandonedCartReminderAsync(cart, user);
            cart.ReminderSentAt = DateTime.UtcNow;
            sentCount++;
        }
        await db.SaveChangesAsync(ct);

        _logger.LogInformation("AbandonedCartReminderService sent {Count} reminder(s)", sentCount);
    }
}
