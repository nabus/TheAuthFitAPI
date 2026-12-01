using System.Net;
using System.Net.Mail;
using System.Text;
using TheAuthFit.API.Models;
using TheAuthFit.API.Data;

namespace TheAuthFit.API.Services;

public interface INotificationService
{
    Task SendEmailAsync(string to, string subject, string body);
    Task SendTemplatedSmsAsync(string toPhone, string templateKey, string[] values, Guid? orderId = null);
    Task SendOrderConfirmationAsync(Order order, AppUser user);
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

    public async Task SendEmailAsync(string to, string subject, string body)
    {
        try
        {
            using var client = new SmtpClient(_config["Email:SmtpHost"], _config.GetValue<int>("Email:SmtpPort"))
            {
                Credentials = new NetworkCredential(_config["Email:Username"], _config["Email:Password"]),
                EnableSsl = true
            };
            var mail = new MailMessage(_config["Email:FromAddress"]!, to, subject, body);
            await client.SendMailAsync(mail);
            await Log(null, "EMAIL", to, "SENT");
        }
        catch
        {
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
        var subject = $"Order Confirmed - {order.OrderNumber} | The Auth Fit";
        var body = $"Hi {user.FullName ?? "there"},\n\nYour order {order.OrderNumber} for INR {order.TotalAmount} " +
                   $"has been confirmed and is being processed. Thank you for shopping with The Auth Fit.";

        // Email is optional - only send if the shopper provided one at signup.
        if (!string.IsNullOrWhiteSpace(user.Email))
            await SendEmailAsync(user.Email, subject, body);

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