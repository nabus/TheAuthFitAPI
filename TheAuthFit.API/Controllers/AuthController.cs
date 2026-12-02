using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Models;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Public customer auth. Phone (E.164, e.g. "+91XXXXXXXXXX") is the single mandatory,
/// OTP-verified identifier - order SMS, delivery and support all depend on it.
///
///   send-otp -> verify-otp (returns a short-lived verificationToken) -> login
///
/// /login REFUSES to issue a session without a verificationToken for the same phone, so a
/// phone number can't be claimed just by typing it.
/// </summary>
[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private static readonly TimeSpan PhoneProofLifetime = TimeSpan.FromMinutes(10);

    private readonly ApplicationDbContext _db;
    private readonly IOtpService _otp;
    private readonly IJwtService _jwt;

    public AuthController(ApplicationDbContext db, IOtpService otp, IJwtService jwt)
    {
        _db = db; _otp = otp; _jwt = jwt;
    }

    /// <summary>Send an SMS (DLT template via MSG91) OTP to a phone number.</summary>
    [HttpPost("send-otp")]
    public async Task<IActionResult> SendOtp(SendOtpRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.Target))
            return BadRequest("Phone number is required.");

        try
        {
            await _otp.GenerateAndSendAsync(req.Target, req.Channel, req.Purpose);
            return Ok(new { message = $"OTP sent via {req.Channel}." });
        }
        catch (OtpCooldownException ex)
        {
            return StatusCode(429, new { message = ex.Message, secondsRemaining = ex.SecondsRemaining });
        }
    }

    /// <summary>Verify the phone OTP. Returns a proof token the frontend must hand to /login .</summary>
    [HttpPost("verify-otp")]
    public async Task<IActionResult> VerifyOtp(VerifyOtpRequest req)
    {
        var ok = await _otp.VerifyAsync(req.Target, req.Purpose, req.Code);
        if (!ok) return BadRequest(new { message = "Invalid or expired code." });

        var proof = _jwt.CreateProofToken("phone", new Dictionary<string, string> { ["x_phone"] = req.Target }, PhoneProofLifetime);
        return Ok(new { verified = true, verificationToken = proof });
    }

    /// <summary>
    /// Login (existing phone) or signup (new phone + name + optional email) - only with proof
    /// from /verify-otp that this exact phone number was just verified.
    /// </summary>
    [HttpPost("login")]
    public async Task<IActionResult> Login(CustomerLoginRequest req)
    {
        if (!PhoneIsProven(req.VerificationToken, req.Phone))
            return Unauthorized(new { message = "Phone number is not verified. Please request a new code." });

        var email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
        var fullName = string.IsNullOrWhiteSpace(req.FullName) ? null : req.FullName.Trim();
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Phone == req.Phone);

        // Checked before anything else - a deactivated/blacklisted shopper is blocked from
        // signing back in at all, regardless of whether their name/email are already on file.
        if (user != null && user.Status != "ACTIVE")
        {
            var message = user.Status == "BLACKLISTED"
                ? "This account has been suspended. Please contact support."
                : "This account has been deactivated. Please contact support.";
            return StatusCode(403, new { code = $"ACCOUNT_{user.Status}", message });
        }

        // A name is mandatory: orders, delivery and returns all use it. A first-time shopper (or an
        // older account that never gave one) is asked for it and retries with the same verificationToken.
        if (fullName is { Length: < 2 })
            return BadRequest(new { code = "NAME_INVALID", message = "Please enter your full name." });
        if (fullName is null && string.IsNullOrWhiteSpace(user?.FullName))
            return BadRequest(new { code = "NAME_REQUIRED", message = "Please tell us your name to finish signing in." });
        if (fullName is { Length: > 200 })
            return BadRequest(new { code = "NAME_INVALID", message = "That name is too long." });

        if (email != null && await EmailUsedByAnother(email, user?.Id))
            return BadRequest(new { code = "EMAIL_IN_USE", message = "This email is already linked to another account." });

        if (user is null)
        {
            user = new AppUser { Phone = req.Phone, Email = email, FullName = fullName, PhoneVerified = true };
            _db.Users.Add(user);
        }
        else
        {
            user.PhoneVerified = true;
            if (fullName != null) user.FullName = fullName;
            if (email != null) user.Email = email;
        }
        await _db.SaveChangesAsync();

        return IssueSession(user);
    }

    // ------------------------------------------------------------------ helpers

    private bool PhoneIsProven(string verificationToken, string phone)
    {
        var proof = _jwt.ReadProofToken(verificationToken, "phone");
        return proof != null && proof.TryGetValue("x_phone", out var provedPhone) && provedPhone == phone;
    }

    private Task<bool> EmailUsedByAnother(string email, Guid? exceptUserId) =>
        _db.Users.AnyAsync(u => u.Email == email && (exceptUserId == null || u.Id != exceptUserId));

    private IActionResult IssueSession(AppUser user)
    {
        var (token, expiresAt) = _jwt.GenerateCustomerToken(user.Id, user.Phone);
        return Ok(new AuthResponse(token, expiresAt, new { user.Id, user.Phone, user.Email, user.FullName }));
    }
}