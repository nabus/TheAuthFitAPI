using System.Net.Mail;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// "My profile": the signed-in shopper views and edits their own name, email and (optional) gender.
/// The phone number is read-only here - it's the OTP-verified login identifier, so changing it
/// would need its own verification flow.
/// </summary>
[ApiController]
[Route("api/account/profile")]
[Authorize(Policy = "CustomerOnly")]
public class ProfileController : ControllerBase
{
    private static readonly string[] AllowedGenders = { "MALE", "FEMALE", "OTHER" };

    private readonly ApplicationDbContext _db;
    public ProfileController(ApplicationDbContext db) => _db = db;

    private Guid CurrentUserId => Guid.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var user = await _db.Users.FindAsync(CurrentUserId);
        return user is null ? NotFound() : Ok(ToDto(user));
    }

    [HttpPut]
    public async Task<IActionResult> Update(UpdateProfileRequest req)
    {
        var user = await _db.Users.FindAsync(CurrentUserId);
        if (user is null) return NotFound();

        var name = req.FullName?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length < 2)
            return BadRequest(new { message = "Please enter your full name." });
        if (name.Length > 200)
            return BadRequest(new { message = "That name is too long." });

        var email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
        if (email != null)
        {
            if (email.Length > 200 || !IsValidEmail(email))
                return BadRequest(new { message = "Please enter a valid email address." });
            if (await _db.Users.AnyAsync(u => u.Email == email && u.Id != user.Id))
                return BadRequest(new { message = "This email is already linked to another account." });
        }

        string? gender = null;
        if (!string.IsNullOrWhiteSpace(req.Gender))
        {
            gender = req.Gender.Trim().ToUpperInvariant();
            if (!AllowedGenders.Contains(gender))
                return BadRequest(new { message = "Please choose one of the listed options for gender." });
        }

        user.FullName = name;
        if (!string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase))
        {
            user.Email = email;
            user.EmailVerified = false;     // a changed address hasn't been verified
        }
        user.Gender = gender;

        await _db.SaveChangesAsync();
        return Ok(ToDto(user));
    }

    /// <summary>
    /// Sets the shopper's sign-in password, so /api/auth/login-password works for this phone
    /// afterwards. The very first time (PasswordHash is still null - this account has only ever
    /// signed in by OTP) no CurrentPassword is required; changing an existing one does require it.
    /// </summary>
    [HttpPut("password")]
    public async Task<IActionResult> SetPassword(SetPasswordRequest req)
    {
        var user = await _db.Users.FindAsync(CurrentUserId);
        if (user is null) return NotFound();

        if (string.IsNullOrEmpty(req.NewPassword) || req.NewPassword.Length < 8)
            return BadRequest(new { message = "Password must be at least 8 characters." });
        if (req.NewPassword.Length > 200)
            return BadRequest(new { message = "That password is too long." });

        if (!string.IsNullOrEmpty(user.PasswordHash))
        {
            if (string.IsNullOrEmpty(req.CurrentPassword) || !BCrypt.Net.BCrypt.Verify(req.CurrentPassword, user.PasswordHash))
                return BadRequest(new { message = "Current password is incorrect." });
        }

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
        await _db.SaveChangesAsync();
        return Ok(ToDto(user));
    }

    private static bool IsValidEmail(string email)
    {
        try { return new MailAddress(email).Address == email; }
        catch { return false; }
    }

    private static ProfileDto ToDto(Models.AppUser u) =>
        new(u.Id, u.Phone, u.FullName, u.Email, u.Gender, !string.IsNullOrEmpty(u.PasswordHash));
}
