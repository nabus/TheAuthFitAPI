using Microsoft.AspNetCore.Mvc;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Public "Contact us" form - no login required, open to any storefront visitor (same pattern as
/// ChatController: no [Authorize], since a guest with a question must be able to use it). Every
/// valid submission is emailed straight to the support inbox (Contact:ToAddress in
/// appsettings.json, falling back to support@theauthfit.com) via the same SMTP path order/stock
/// emails already use (NotificationService.SendEmailAsync) - nothing is stored in the database,
/// this is a one-way notification, not a ticketing system.
/// </summary>
[ApiController]
[Route("api/contact")]
public class ContactController : ControllerBase
{
    private readonly INotificationService _notifications;
    private readonly IConfiguration _config;
    private readonly ILogger<ContactController> _logger;

    private const int MaxNameLength = 100;
    private const int MaxSubjectLength = 150;
    private const int MaxMessageLength = 4000;

    public ContactController(INotificationService notifications, IConfiguration config, ILogger<ContactController> logger)
    {
        _notifications = notifications;
        _config = config;
        _logger = logger;
    }

    [HttpPost]
    public async Task<IActionResult> Submit(ContactRequestDto req)
    {
        // Honeypot: the real form keeps this field empty and visually hidden (see
        // contact.component.ts), so only a bot that fills every field blindly ever sets it.
        // Report success without doing anything, so the bot has no signal to adapt on.
        if (!string.IsNullOrWhiteSpace(req.Website)) return Ok();

        if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Email) || string.IsNullOrWhiteSpace(req.Message))
            return BadRequest("Name, email and message are required.");
        if (!IsValidEmail(req.Email)) return BadRequest("Please enter a valid email address.");
        if (req.Name.Trim().Length > MaxNameLength) return BadRequest($"Name is too long (max {MaxNameLength} characters).");
        if (!string.IsNullOrWhiteSpace(req.Subject) && req.Subject.Trim().Length > MaxSubjectLength)
            return BadRequest($"Subject is too long (max {MaxSubjectLength} characters).");
        if (req.Message.Trim().Length > MaxMessageLength) return BadRequest($"Message is too long (max {MaxMessageLength} characters).");

        var toAddress = _config["Contact:ToAddress"];
        if (string.IsNullOrWhiteSpace(toAddress)) toAddress = "support@theauthfit.com";

        var name = req.Name.Trim();
        var email = req.Email.Trim();
        var subjectText = req.Subject?.Trim();
        var subjectLine = string.IsNullOrWhiteSpace(subjectText)
            ? $"New contact form message from {name}"
            : $"[Contact] {subjectText} - {name}";

        var body = "New message from the Contact us form on theauthfit.com\n\n" +
                   $"Name: {name}\n" +
                   $"Email: {email}\n" +
                   (string.IsNullOrWhiteSpace(req.Phone) ? "" : $"Phone: {req.Phone.Trim()}\n") +
                   $"\nMessage:\n{req.Message.Trim()}\n";

        try
        {
            // ReplyTo is the submitter's own address, so support can just hit reply in their
            // mail client and land on the shopper - never trusted for anything beyond that, and
            // already validated above with IsValidEmail.
            await _notifications.SendEmailAsync(toAddress, subjectLine, body, replyTo: email);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Contact form email to {To} failed to send", toAddress);
            return StatusCode(502, "Sorry, we couldn't send your message right now. Please try again in a moment, or email us directly.");
        }

        return Ok();
    }

    private static bool IsValidEmail(string email)
    {
        try { return new System.Net.Mail.MailAddress(email.Trim()).Address == email.Trim(); }
        catch { return false; }
    }
}
