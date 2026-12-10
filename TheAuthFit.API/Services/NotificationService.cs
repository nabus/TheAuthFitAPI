using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Models;
using TheAuthFit.API.Data;

namespace TheAuthFit.API.Services;

public interface INotificationService
{
    Task SendEmailAsync(string to, string subject, string body, string? replyTo = null);
    Task SendTemplatedSmsAsync(string toPhone, string templateKey, string[] values, Guid? orderId = null);
    Task SendOrderConfirmationAsync(Order order, AppUser user);
    Task SendOrderShippedAsync(Order order, AppUser user);
    Task SendOrderDeliveredAsync(Order order, AppUser user);
    Task SendOrderCancelledAsync(Order order, AppUser user);
    Task SendRefundProcessedAsync(Order order, AppUser user, decimal amount);
    /// <summary>SMS sent from AdminReturnsController the moment a return's Shiprocket reverse
    /// pickup is successfully scheduled, so the shopper knows a courier is coming and roughly
    /// who/when.</summary>
    Task SendReturnPickupScheduledAsync(ReturnRequest returnRequest, Order order, AppUser user);
    /// <summary>Emails (and, once a DLT template is registered, SMS's) every unnotified
    /// StockAlert subscriber for this variant, then marks them notified. No-op if nobody is
    /// subscribed. See AdminInventoryController.Adjust / AdminProductsController.Update.</summary>
    Task NotifyBackInStockAsync(Guid variantId);
    /// <summary>Emails (email-only for now, same as NotifyBackInStockAsync) every unnotified
    /// VariantAvailabilityAlert subscriber for this exact product/size/color, then marks them
    /// notified. Called from AdminProductsController.Update right after a brand-new variant is
    /// saved for that combination - this is for "this size/color didn't exist before, now it
    /// does", not a restock of something that already existed (that's NotifyBackInStockAsync).</summary>
    Task NotifyVariantAvailableAsync(Guid productId, string size, int? colorLookupId);
    /// <summary>One reminder email (and SMS, once a DLT template is registered) for a cart
    /// that's been sitting untouched since it was linked to this user. Called by
    /// AbandonedCartReminderService - never sends twice for the same cart (caller checks
    /// Cart.ReminderSentAt first).</summary>
    Task SendAbandonedCartReminderAsync(Cart cart, AppUser user);
}

/// <summary>
/// Wraps SMTP email + DLT-compliant SMS (MSG91 on top of the Airtel DLT registration). MSG91's
/// REST API is called directly via HttpClient, consistent with how Razorpay is called. All sends are logged to
/// notification_log for auditing/debugging.
/// </summary>
public class NotificationService : INotificationService
{
    private readonly IConfiguration _config;
    private readonly ApplicationDbContext _db;
    private readonly HttpClient _http;
    private readonly ILogger<NotificationService> _logger;

    public NotificationService(IConfiguration config, ApplicationDbContext db, IHttpClientFactory httpFactory, ILogger<NotificationService> logger)
    {
        _logger = logger;
        _config = config;
        _db = db;
        _http = httpFactory.CreateClient();
    }

    public async Task SendEmailAsync(string to, string subject, string body, string? replyTo = null)
    {
        try
        {
            using var client = new SmtpClient(_config["Email:SmtpHost"], _config.GetValue<int>("Email:SmtpPort"))
            {
                Credentials = new NetworkCredential(_config["Email:Username"], _config["Email:Password"]),
                EnableSsl = true
            };
            var mail = new MailMessage(_config["Email:FromAddress"]!, to, subject, body)
            {
                // The MailMessage(from, to, subject, body) constructor defaults IsBodyHtml to
                // false - without this every caller's HTML body (gift cards, campaigns, digests,
                // all built with <p>/<table> markup) was being sent as literal plain text, so
                // recipients saw raw tags instead of a rendered email.
                IsBodyHtml = true
            };
            // Lets the recipient just hit "Reply" in their mail client and land on the actual
            // sender's address (e.g. a Contact-us submitter) instead of the shared From address -
            // never set from anything other than a caller-supplied, already-validated address.
            if (!string.IsNullOrWhiteSpace(replyTo)) mail.ReplyToList.Add(replyTo);
            await client.SendMailAsync(mail);
            await Log(null, "EMAIL", to, "SENT");
        }
        catch (Exception ex)
        {
            // Logged here (clearly tagged as a NotificationService/EMAIL failure, same as the
            // SMS path below) so an email outage is never confused with a payment failure in
            // the admin error log - it's a separate, non-critical channel. Still rethrown so
            // callers that want to react to it can, but every caller of SendEmailAsync already
            // wraps this in its own try/catch rather than letting it escape further.
            _logger.LogError(ex, "Email to {To} failed to send", to);
            await Log(null, "EMAIL", to, "FAILED");
            throw;
        }
    }

    /// <summary>
    /// Sends a DLT-compliant SMS through MSG91's Flow API. Under India's TRAI DLT rules, SMS
    /// text can't be free-form: every message must match a template registered on the DLT
    /// portal (Airtel) under your Principal Entity (PE) ID and sender header, and that
    /// template must be added in MSG91 (which gives it a Template/Flow ID). So instead of
    /// a message string, callers pass a template key ("Otp", "OrderConfirmation") plus the
    /// ordered variable values; the template ID and variable names come from the
    /// Sms:Templates section of appsettings.json. MSG91 fills the variables into the
    /// approved text and sends it from your registered header.
    /// If Sms:LogOnly is true (or the AuthKey is still a placeholder) nothing is sent; the
    /// values are written to the console instead so local development works without credits.
    /// </summary>
    public async Task SendTemplatedSmsAsync(string toPhone, string templateKey, string[] values, Guid? orderId = null)
    {
        // MSG91 wants the number with country code and no "+" (e.g. 919876543210).
        var mobile = new string(toPhone.Where(char.IsDigit).ToArray());

        var authKey = _config["Sms:AuthKey"];
        var flowId = _config[$"Sms:Templates:{templateKey}:FlowId"];
        var varNames = _config.GetSection($"Sms:Templates:{templateKey}:Variables").Get<string[]>() ?? Array.Empty<string>();

        var logOnly = _config.GetValue<bool>("Sms:LogOnly") || string.IsNullOrWhiteSpace(authKey) || authKey.StartsWith("REPLACE");
        if (logOnly)
        {
            _logger.LogWarning("[SMS LOG-ONLY] template={Template} to={To} values=[{Values}]", templateKey, mobile, string.Join(", ", values));
            await Log(orderId, "SMS", toPhone, "LOGGED");
            return;
        }

        try
        {
            if (string.IsNullOrWhiteSpace(flowId) || flowId.StartsWith("REPLACE"))
                throw new InvalidOperationException($"Sms:Templates:{templateKey}:FlowId is not configured.");

            var recipient = new Dictionary<string, string> { ["mobiles"] = mobile };
            for (var i = 0; i < varNames.Length && i < values.Length; i++)
                recipient[varNames[i]] = values[i];

            var payload = new Dictionary<string, object>
            {
                ["template_id"] = flowId,
                ["short_url"] = "0",
                ["recipients"] = new[] { recipient }
            };

            var req = new HttpRequestMessage(HttpMethod.Post, "https://control.msg91.com/api/v5/flow/")
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            req.Headers.Add("authkey", authKey);
            req.Headers.Add("accept", "application/json");

            var resp = await _http.SendAsync(req);
            var respBody = await resp.Content.ReadAsStringAsync();

            // MSG91 can return HTTP 200 with {"type":"error", ...} in the body, so parse the
            // body and check its "type" field as well as the HTTP status.
            var apiType = "";
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(respBody);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("type", out var t))
                    apiType = t.ToString();
            }
            catch { /* non-JSON body: fall back to the HTTP status alone */ }

            var ok = resp.IsSuccessStatusCode && !apiType.Equals("error", StringComparison.OrdinalIgnoreCase);

            // Always log MSG91's reply - it's the first place to look when an SMS doesn't arrive.
            if (ok)
                _logger.LogWarning("MSG91 accepted SMS to {To} (template {Template}): {Body}", mobile, templateKey, respBody);
            else
                _logger.LogWarning("MSG91 SMS to {To} failed ({StatusCode}): {Body}", mobile, (int)resp.StatusCode, respBody);

            await Log(orderId, "SMS", toPhone, ok ? "SENT" : "FAILED");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MSG91 SMS to {To} threw an exception", mobile);
            await Log(orderId, "SMS", toPhone, "FAILED");
        }
    }

    public async Task SendOrderConfirmationAsync(Order order, AppUser user)
    {
        // Same PublicBaseUrl config key NotifyBackInStockAsync/SendAbandonedCartReminderAsync
        // already use below - must be set to the real storefront origin (e.g.
        // https://theauthfit.com) in appsettings.Production.json on the server, or this link
        // renders as a bare path with no domain.
        var orderUrl = $"{_config["PublicBaseUrl"]}/account/orders/{order.Id}";
        var subject = $"Order Confirmed - {order.OrderNumber} | The Auth Fit";
        var body = $"Hi {user.FullName ?? "there"},\n\nYour order {order.OrderNumber} for INR {order.TotalAmount} " +
                   $"has been confirmed and is being processed. Thank you for shopping with The Auth Fit.\n\n" +
                   $"View your order: {orderUrl}";

        // Email is optional - only send if the shopper provided one at signup. SendEmailAsync
        // rethrows on failure (so other callers can tell it didn't go out), but email and SMS
        // here are two independent channels - a broken/misconfigured mailbox must never stop
        // the SMS below from being attempted. Already logged inside SendEmailAsync, so this
        // catch just needs to stop the exception here rather than log it again.
        if (!string.IsNullOrWhiteSpace(user.Email))
        {
            try { await SendEmailAsync(user.Email, subject, body); }
            catch { /* already logged by SendEmailAsync */ }
        }

        // Values map to the DLT template, in order:
        //   "Hi {#var#}, your order {#var#} of Rs. {#var#} has been confirmed. ..."
        //   var1 = customer name, var2 = order number, var3 = amount.
        // Must line up with Sms:Templates:OrderConfirmation:Variables in appsettings.json.
        // DLT variables are length-limited, so the name is trimmed to its first 30 characters.
        var name = string.IsNullOrWhiteSpace(user.FullName) ? "Customer" : user.FullName.Trim();
        if (name.Length > 30) name = name[..30];

        await SendTemplatedSmsAsync(user.Phone, "OrderConfirmation",
            new[] { name, order.OrderNumber, order.TotalAmount.ToString("F2") }, order.Id);
    }

    /// <summary>
    /// SMS-only (no email) - sent from AdminOrdersController the moment an order's status
    /// flips to SHIPPED. Matches the Airtel-DLT-registered "AuthFit_Order_Shipped" template
    /// exactly: "Your THE AUTH FIT order {#alp#} has been shipped via {#alp#}. Tracking ID:
    /// {#alp#}. It will be delivered soon." - note there's no customer name in this template,
    /// only order number / courier / tracking id, in that order. Needs
    /// Sms:Templates:OrderShipped:FlowId set to the real MSG91 flow id once that template is
    /// added there (still a placeholder as of this writing - see appsettings.json).
    /// </summary>
    public async Task SendOrderShippedAsync(Order order, AppUser user)
    {
        var courier = string.IsNullOrWhiteSpace(order.CourierName) ? "our courier partner" : order.CourierName;
        var tracking = string.IsNullOrWhiteSpace(order.TrackingNumber) ? "will be shared soon" : order.TrackingNumber;

        await SendTemplatedSmsAsync(user.Phone, "OrderShipped",
            new[] { order.OrderNumber, courier, tracking }, order.Id);
    }

    /// <summary>
    /// SMS-only - sent from AdminOrdersController the moment an order's status flips to
    /// DELIVERED. Matches "AuthFit_Order_Delivered": "Hi {#alp#}, your order {#alp#} has
    /// been delivered. We hope you love it! ..." - variables are name, order number.
    /// Same FlowId caveat as SendOrderShippedAsync above.
    /// </summary>
    public async Task SendOrderDeliveredAsync(Order order, AppUser user)
    {
        var name = string.IsNullOrWhiteSpace(user.FullName) ? "Customer" : user.FullName.Trim();
        if (name.Length > 30) name = name[..30];

        await SendTemplatedSmsAsync(user.Phone, "OrderDelivered",
            new[] { name, order.OrderNumber }, order.Id);
    }

    /// <summary>
    /// SMS-only - sent from AdminOrdersController the moment an order's status flips to
    /// CANCELLED. Matches "AuthFit_Order_Cancelled": "Hi {#alp#}, your order {#alp#} has been
    /// cancelled. If you have already paid, the refund will be processed within 5-7 working
    /// days. ..." - variables are name, order number. Same FlowId caveat as the others.
    /// </summary>
    public async Task SendOrderCancelledAsync(Order order, AppUser user)
    {
        var name = string.IsNullOrWhiteSpace(user.FullName) ? "Customer" : user.FullName.Trim();
        if (name.Length > 30) name = name[..30];

        await SendTemplatedSmsAsync(user.Phone, "OrderCancelled",
            new[] { name, order.OrderNumber }, order.Id);
    }

    /// <summary>
    /// SMS-only - sent from AdminReturnsController.IssueRefund only after Razorpay's Refund
    /// API has actually confirmed the refund (never before). Matches
    /// "AuthFit_Refund_Processed": "Hi {#alp#}, a refund of Rs.{#num#} for order {#alp#} has
    /// been processed to your original payment method. It may take 5-7 working days to
    /// reflect. ..." - variables are name, amount, order number, in that order. "amount" is
    /// the real amount Razorpay just refunded, not one admin typed by hand.
    /// </summary>
    public async Task SendRefundProcessedAsync(Order order, AppUser user, decimal amount)
    {
        var name = string.IsNullOrWhiteSpace(user.FullName) ? "Customer" : user.FullName.Trim();
        if (name.Length > 30) name = name[..30];

        await SendTemplatedSmsAsync(user.Phone, "RefundProcessed",
            new[] { name, amount.ToString("F2"), order.OrderNumber }, order.Id);
    }

    /// <summary>
    /// SMS-only - sent from AdminReturnsController.TrySchedulePickupAsync once Shiprocket has
    /// actually confirmed the reverse-pickup shipment (never before, and never on a failed
    /// attempt). Matches the Airtel-DLT-registered "AuthFit_Return_Pickup_Scheduled" template
    /// exactly: "Hi {#var#}, return pickup for order {#var#} is scheduled on {#var#}. Please
    /// keep the item packed with tags intact. - THE AUTH FIT" - variables are name, order
    /// number, pickup date (IST, day-month-year) - no courier/AWB in this template. Needs
    /// Sms:Templates:ReturnPickupScheduled:FlowId set to the real MSG91 flow id once that
    /// template is added there (still a placeholder as of this writing - see appsettings.json).
    /// </summary>
    public async Task SendReturnPickupScheduledAsync(ReturnRequest returnRequest, Order order, AppUser user)
    {
        var name = string.IsNullOrWhiteSpace(user.FullName) ? "Customer" : user.FullName.Trim();
        if (name.Length > 30) name = name[..30];

        var scheduledAt = returnRequest.PickupScheduledAt ?? DateTime.UtcNow;
        var istDate = TimeZoneInfo.ConvertTimeFromUtc(scheduledAt, TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata"));
        var pickupDate = istDate.ToString("dd-MM-yyyy");

        await SendTemplatedSmsAsync(user.Phone, "ReturnPickupScheduled",
            new[] { name, order.OrderNumber, pickupDate }, order.Id);
    }

    /// <summary>
    /// Email-only for now (SMS needs a DLT-registered "BackInStock" template + real FlowId in
    /// Sms:Templates:BackInStock - see appsettings.json.example; SendTemplatedSmsAsync below
    /// safely no-ops to a log line until that's configured, same as every other template was
    /// before its FlowId was filled in). Queries StockAlerts directly rather than taking a
    /// list from the caller, so every call site (stock adjustment, direct edit) triggers the
    /// exact same logic with no risk of drifting apart.
    /// </summary>
    public async Task NotifyBackInStockAsync(Guid variantId)
    {
        var alerts = await _db.StockAlerts.Where(a => a.VariantId == variantId && a.NotifiedAt == null).ToListAsync();
        if (alerts.Count == 0) return;

        var variant = await _db.ProductVariants.Include(v => v.Product).Include(v => v.SizeLookup).Include(v => v.ColorLookup)
            .FirstOrDefaultAsync(v => v.Id == variantId);
        if (variant?.Product is null) return;

        var userIds = alerts.Select(a => a.UserId).ToList();
        var users = await _db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u);

        var variantLabel = string.Join(" / ", new[] { variant.SizeLookup?.Label, variant.ColorLookup?.Label }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var productUrl = $"{_config["PublicBaseUrl"]}/product/{variant.Product.Slug}";

        foreach (var alert in alerts)
        {
            if (users.TryGetValue(alert.UserId, out var user) && !string.IsNullOrWhiteSpace(user.Email))
            {
                var subject = $"Back in stock: {variant.Product.Name} | The Auth Fit";
                var suffix = variantLabel.Length > 0 ? $" ({variantLabel})" : "";
                var body = $"Hi {user.FullName ?? "there"},\n\nGood news - {variant.Product.Name}{suffix} is back in stock. " +
                           $"Grab it before it sells out again: {productUrl}\n\nThe Auth Fit";
                try { await SendEmailAsync(user.Email, subject, body); } catch { /* already logged by SendEmailAsync */ }
            }
            alert.NotifiedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
    }

    public async Task NotifyVariantAvailableAsync(Guid productId, string size, int? colorLookupId)
    {
        var alerts = await _db.VariantAvailabilityAlerts.Where(a =>
            a.ProductId == productId && a.Size == size && a.ColorLookupId == colorLookupId && a.NotifiedAt == null)
            .ToListAsync();
        if (alerts.Count == 0) return;

        var product = await _db.Products.FindAsync(productId);
        if (product is null) return;

        var userIds = alerts.Select(a => a.UserId).ToList();
        var users = await _db.Users.Where(u => userIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u);

        var colorSuffix = colorLookupId.HasValue ? $"?color={colorLookupId}" : "";
        var productUrl = $"{_config["PublicBaseUrl"]}/product/{product.Slug}{colorSuffix}";

        foreach (var alert in alerts)
        {
            if (users.TryGetValue(alert.UserId, out var user) && !string.IsNullOrWhiteSpace(user.Email))
            {
                var subject = $"Now available: {product.Name} ({size}) | The Auth Fit";
                var body = $"Hi {user.FullName ?? "there"},\n\nGood news - {product.Name} is now available in size {size}. " +
                           $"Grab it before it sells out: {productUrl}\n\nThe Auth Fit";
                try { await SendEmailAsync(user.Email, subject, body); } catch { /* already logged by SendEmailAsync */ }
            }
            alert.NotifiedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync();
    }

    /// <summary>
    /// Email-only for now, same DLT caveat as NotifyBackInStockAsync ("AbandonedCart" template).
    /// The link drops straight into the cart rather than a generic homepage link, since the
    /// whole point is getting them back to exactly what they left behind.
    /// </summary>
    public async Task SendAbandonedCartReminderAsync(Cart cart, AppUser user)
    {
        if (string.IsNullOrWhiteSpace(user.Email)) return;

        var cartUrl = $"{_config["PublicBaseUrl"]}/cart";
        var subject = "You left something in your bag | The Auth Fit";
        var body = $"Hi {user.FullName ?? "there"},\n\nYou still have items waiting in your bag. " +
                   $"Come back and finish checking out before they sell out: {cartUrl}\n\nThe Auth Fit";
        try { await SendEmailAsync(user.Email, subject, body); } catch { /* already logged by SendEmailAsync */ }
    }

    private async Task Log(Guid? orderId, string channel, string recipient, string status)
    {
        _db.NotificationLogs.Add(new NotificationLog
        {
            OrderId = orderId,
            Channel = channel,
            Recipient = recipient,
            Status = status
        });
        await _db.SaveChangesAsync();
    }
}