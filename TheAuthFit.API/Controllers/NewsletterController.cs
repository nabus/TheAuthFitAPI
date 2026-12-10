using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Public newsletter opt-in/opt-out - no login required (same "open to any storefront visitor"
/// pattern as ContactController: no [Authorize]). Subscribe is idempotent (re-subscribing an
/// already-subscribed email, or re-activating an unsubscribed one, just returns success either
/// way) so the footer form never has to distinguish "new" from "already on the list".
/// </summary>
[ApiController]
[Route("api/newsletter")]
public class NewsletterController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public NewsletterController(ApplicationDbContext db) { _db = db; }

    [HttpPost("subscribe")]
    public async Task<IActionResult> Subscribe(NewsletterSubscribeRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Email) || !req.Email.Contains('@'))
            return BadRequest(new { message = "Enter a valid email address." });

        var email = req.Email.Trim().ToLowerInvariant();
        var existing = await _db.NewsletterSubscribers.FirstOrDefaultAsync(s => s.Email == email);
        if (existing != null)
        {
            if (existing.Status == "UNSUBSCRIBED")
            {
                existing.Status = "SUBSCRIBED";
                existing.UnsubscribedAt = null;
                await _db.SaveChangesAsync();
            }
            return Ok(new { message = "You're on the list!" });
        }

        _db.NewsletterSubscribers.Add(new NewsletterSubscriber { Email = email });
        await _db.SaveChangesAsync();
        return Ok(new { message = "You're on the list!" });
    }

    /// <summary>Hit from the one-click unsubscribe link in every marketing email's footer - the
    /// token (not the email itself) is the credential, so no login is needed.</summary>
    [HttpPost("unsubscribe/{token}")]
    public async Task<IActionResult> Unsubscribe(string token)
    {
        var sub = await _db.NewsletterSubscribers.FirstOrDefaultAsync(s => s.UnsubscribeToken == token);
        if (sub is null) return NotFound(new { message = "This unsubscribe link is no longer valid." });

        sub.Status = "UNSUBSCRIBED";
        sub.UnsubscribedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        return Ok(new { message = "You've been unsubscribed.", email = sub.Email });
    }
}
