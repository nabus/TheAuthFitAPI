using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.Models;

namespace TheAuthFit.API.Services;

public interface IOtpService
{
    Task<Guid> GenerateAndSendAsync(string target, string channel, string purpose);
    Task<bool> VerifyAsync(string target, string purpose, string code);
}

/// <summary>Thrown when a resend is requested before Otp:ResendCooldownSeconds has elapsed since
/// the last code for the same target+purpose - stops a shopper (or a bug/double-click) from
/// hammering the SMS gateway with repeat sends for one number.</summary>
public class OtpCooldownException : Exception
{
    public int SecondsRemaining { get; }
    public OtpCooldownException(int secondsRemaining)
        : base($"Please wait {secondsRemaining}s before requesting another code.")
    {
        SecondsRemaining = secondsRemaining;
    }
}

/// <summary>
/// Generates OTPs, stores only a bcrypt hash (never the plaintext code) and dispatches
/// via email or SMS (DLT template via MSG91) through INotificationService. Purpose examples: LOGIN,
/// VERIFY_EMAIL, VERIFY_PHONE. Channel: EMAIL, SMS.
/// </summary>
public class OtpService : IOtpService
{
    private readonly ApplicationDbContext _db;
    private readonly INotificationService _notifications;
    private readonly IConfiguration _config;

    public OtpService(ApplicationDbContext db, INotificationService notifications, IConfiguration config)
    {
        _db = db;
        _notifications = notifications;
        _config = config;
    }

    public async Task<Guid> GenerateAndSendAsync(string target, string channel, string purpose)
    {
        var digits = _config.GetValue<int>("Otp:LengthDigits", 6);
        var expiryMinutes = _config.GetValue<int>("Otp:ExpiryMinutes", 5);
        var cooldownSeconds = _config.GetValue<int>("Otp:ResendCooldownSeconds", 30);

        var last = await _db.OtpRequests
            .Where(o => o.Target == target && o.Purpose == purpose)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefaultAsync();
        if (last != null)
        {
            var elapsed = (DateTime.UtcNow - last.CreatedAt).TotalSeconds;
            if (elapsed < cooldownSeconds)
                throw new OtpCooldownException((int)Math.Ceiling(cooldownSeconds - elapsed));
        }

        var code = RandomNumericCode(digits);
        var entity = new OtpRequest
        {
            Target = target,
            Channel = channel,
            Purpose = purpose,
            OtpHash = BCrypt.Net.BCrypt.HashPassword(code),
            ExpiresAt = DateTime.UtcNow.AddMinutes(expiryMinutes)
        };
        _db.OtpRequests.Add(entity);
        await _db.SaveChangesAsync();

        if (channel == "SMS")
        {
            // DLT: the wording lives in the approved template; we only supply the variables
            // (order = Sms:Templates:Otp:Variables, default: code, expiry minutes).
            await _notifications.SendTemplatedSmsAsync(target, "Otp", new[] { code, expiryMinutes.ToString() });
        }
        else
        {
            var message = $"Your The Auth Fit verification code is {code}. It expires in {expiryMinutes} minutes. Do not share this code.";
            await _notifications.SendEmailAsync(target, "Your OTP for The Auth Fit", message);
        }

        return entity.Id;
    }

    public async Task<bool> VerifyAsync(string target, string purpose, string code)
    {
        var maxAttempts = _config.GetValue<int>("Otp:MaxAttempts", 5);

        var otp = await _db.OtpRequests
            .Where(o => o.Target == target && o.Purpose == purpose && !o.Consumed)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefaultAsync();

        if (otp is null || otp.ExpiresAt < DateTime.UtcNow || otp.Attempts >= maxAttempts)
            return false;

        otp.Attempts++;

        var matches = BCrypt.Net.BCrypt.Verify(code, otp.OtpHash);
        if (matches)
        {
            otp.Consumed = true;
        }

        await _db.SaveChangesAsync();
        return matches;
    }

    private static string RandomNumericCode(int digits)
    {
        var max = (int)Math.Pow(10, digits);
        var n = System.Security.Cryptography.RandomNumberGenerator.GetInt32(0, max);
        return n.ToString(new string('0', digits));
    }
}
