using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers.Admin;

/// <summary>
/// Admin view of the newsletter subscriber list and marketing campaigns. A campaign is created
/// as a DRAFT (editable/deletable), then Send resolves its audience and emails every recipient
/// one at a time via INotificationService.SendEmailAsync - a failure on one recipient is logged
/// and counted, never lets a broken address stop the rest (same philosophy as the low-stock
/// admin digest). This is a simple, synchronous send loop rather than a background job/queue -
/// fine for a subscriber list at this app's scale; a large list would want a queued worker
/// instead, flagged here for whoever outgrows this.
/// </summary>
[ApiController]
[Route("api/admin/marketing")]
[Authorize(Policy = "AdminOnly")]
public class AdminMarketingController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly INotificationService _notifications;
    private readonly IConfiguration _config;
    private readonly ILogger<AdminMarketingController> _logger;

    public AdminMarketingController(ApplicationDbContext db, INotificationService notifications,
        IConfiguration config, ILogger<AdminMarketingController> logger)
    {
        _db = db; _notifications = notifications; _config = config; _logger = logger;
    }

    [HttpGet("subscribers")]
    public async Task<IActionResult> Subscribers([FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 50)
    {
        if (page < 1) page = 1;
        if (pageSize < 1 || pageSize > 200) pageSize = 50;

        var query = _db.NewsletterSubscribers.AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
            query = query.Where(s => EF.Functions.ILike(s.Email, $"%{search.Trim()}%"));

        var totalCount = await query.CountAsync();
        var subscribedCount = await _db.NewsletterSubscribers.CountAsync(s => s.Status == "SUBSCRIBED");
        var items = await query.OrderByDescending(s => s.SubscribedAt)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .Select(s => new AdminNewsletterSubscriberDto(s.Id, s.Email, s.Status, s.SubscribedAt, s.UnsubscribedAt))
            .ToListAsync();

        return Ok(new { items, totalCount, subscribedCount, page, pageSize });
    }

    [HttpGet("campaigns")]
    public async Task<IActionResult> Campaigns()
    {
        var campaigns = await _db.MarketingCampaigns.OrderByDescending(c => c.CreatedAt)
            .Select(c => new AdminCampaignListItemDto(c.Id, c.Subject, c.Audience, c.Status, c.RecipientCount, c.FailedCount, c.CreatedAt, c.SentAt))
            .ToListAsync();
        return Ok(campaigns);
    }

    [HttpGet("campaigns/{id:guid}")]
    public async Task<IActionResult> CampaignDetail(Guid id)
    {
        var c = await _db.MarketingCampaigns.FindAsync(id);
        if (c is null) return NotFound();
        return Ok(new AdminCampaignDetailDto(c.Id, c.Subject, c.Body, c.Audience, c.Status, c.RecipientCount, c.FailedCount, c.CreatedAt, c.SentAt));
    }

    [HttpPost("campaigns")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> CreateCampaign(AdminCreateCampaignRequest req)
    {
        var (valid, error) = ValidateCampaignInput(req);
        if (!valid) return BadRequest(new { message = error });

        var campaign = new MarketingCampaign { Subject = req.Subject.Trim(), Body = req.Body, Audience = req.Audience };
        _db.MarketingCampaigns.Add(campaign);
        await _db.SaveChangesAsync();
        return Ok(new AdminCampaignDetailDto(campaign.Id, campaign.Subject, campaign.Body, campaign.Audience, campaign.Status,
            campaign.RecipientCount, campaign.FailedCount, campaign.CreatedAt, campaign.SentAt));
    }

    [HttpPut("campaigns/{id:guid}")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> UpdateCampaign(Guid id, AdminCreateCampaignRequest req)
    {
        var campaign = await _db.MarketingCampaigns.FindAsync(id);
        if (campaign is null) return NotFound();
        if (campaign.Status != "DRAFT") return BadRequest(new { message = "Only a draft campaign can be edited." });

        var (valid, error) = ValidateCampaignInput(req);
        if (!valid) return BadRequest(new { message = error });

        campaign.Subject = req.Subject.Trim();
        campaign.Body = req.Body;
        campaign.Audience = req.Audience;
        await _db.SaveChangesAsync();
        return Ok(new AdminCampaignDetailDto(campaign.Id, campaign.Subject, campaign.Body, campaign.Audience, campaign.Status,
            campaign.RecipientCount, campaign.FailedCount, campaign.CreatedAt, campaign.SentAt));
    }

    [HttpDelete("campaigns/{id:guid}")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> DeleteCampaign(Guid id)
    {
        var campaign = await _db.MarketingCampaigns.FindAsync(id);
        if (campaign is null) return NotFound();
        if (campaign.Status != "DRAFT") return BadRequest(new { message = "A sent campaign can't be deleted - it's kept as a record of what went out." });

        _db.MarketingCampaigns.Remove(campaign);
        await _db.SaveChangesAsync();
        return NoContent();
    }

    private static (bool valid, string? error) ValidateCampaignInput(AdminCreateCampaignRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Subject)) return (false, "A subject is required.");
        if (string.IsNullOrWhiteSpace(req.Body)) return (false, "Email body is required.");
        if (req.Audience != "SUBSCRIBERS" && req.Audience != "ALL_CUSTOMERS")
            return (false, "Audience must be SUBSCRIBERS or ALL_CUSTOMERS.");
        return (true, null);
    }

    /// <summary>Resolves the audience and emails every recipient. SUBSCRIBERS is the newsletter
    /// opt-in list (Status=SUBSCRIBED only); ALL_CUSTOMERS is every registered account with an
    /// email on file, regardless of newsletter opt-in - intended for an operational/account-wide
    /// notice, not routine promotions, so use it sparingly.</summary>
    [HttpPost("campaigns/{id:guid}/send")]
    [Authorize(Policy = "AdminManage")]
    public async Task<IActionResult> SendCampaign(Guid id)
    {
        var campaign = await _db.MarketingCampaigns.FindAsync(id);
        if (campaign is null) return NotFound();
        if (campaign.Status != "DRAFT") return BadRequest(new { message = "This campaign has already been sent." });

        List<(string Email, string? UnsubscribeToken)> recipients;
        if (campaign.Audience == "SUBSCRIBERS")
        {
            var subscribers = await _db.NewsletterSubscribers.Where(s => s.Status == "SUBSCRIBED")
                .Select(s => new { s.Email, s.UnsubscribeToken }).ToListAsync();
            recipients = subscribers.Select(x => (x.Email, (string?)x.UnsubscribeToken)).ToList();
        }
        else
        {
            var customerEmails = await _db.Users.Where(u => u.Email != null && u.Email != "")
                .Select(u => u.Email!).Distinct().ToListAsync();
            recipients = customerEmails.Select(e => (e, (string?)null)).ToList();
        }

        if (recipients.Count == 0) return BadRequest(new { message = "No recipients found for this audience." });

        campaign.Status = "SENDING";
        await _db.SaveChangesAsync();

        var baseUrl = _config["PublicBaseUrl"];
        var sent = 0;
        var failed = 0;
        foreach (var (email, unsubscribeToken) in recipients)
        {
            try
            {
                var unsubscribeLine = unsubscribeToken != null
                    ? $"<p style=\"font-size:12px;color:#888\"><a href=\"{baseUrl}/unsubscribe/{unsubscribeToken}\">Unsubscribe</a> from these emails.</p>"
                    : "";
                await _notifications.SendEmailAsync(email, campaign.Subject, campaign.Body + unsubscribeLine);
                sent++;
            }
            catch (Exception ex)
            {
                failed++;
                _logger.LogError(ex, "Failed to send campaign {CampaignId} to {Email}", campaign.Id, email);
            }
        }

        campaign.Status = "SENT";
        campaign.RecipientCount = sent;
        campaign.FailedCount = failed;
        campaign.SentAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        return Ok(new AdminCampaignDetailDto(campaign.Id, campaign.Subject, campaign.Body, campaign.Audience, campaign.Status,
            campaign.RecipientCount, campaign.FailedCount, campaign.CreatedAt, campaign.SentAt));
    }
}
