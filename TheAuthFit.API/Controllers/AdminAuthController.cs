using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TheAuthFit.API.Data;
using TheAuthFit.API.DTOs;
using TheAuthFit.API.Services;

namespace TheAuthFit.API.Controllers;

/// <summary>
/// Admin login lives at /api/admin/auth/login - a route the public Angular app never links
/// to from its nav/menus. The Angular admin module is its own lazy-loaded route
/// (e.g. /secure-admin/login) that is likewise not linked from the public shell, and its
/// JWT is signed with a completely separate secret (Jwt:AdminSecret) from customer tokens.
/// </summary>
[ApiController]
[Route("api/admin/auth")]
public class AdminAuthController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IJwtService _jwt;

    public AdminAuthController(ApplicationDbContext db, IJwtService jwt)
    {
        _db = db; _jwt = jwt;
    }

    [HttpPost("login")]
    public async Task<IActionResult> Login(AdminLoginRequest req)
    {
        var admin = await _db.AdminUsers.FirstOrDefaultAsync(a => a.Username == req.Username && a.IsActive);
        if (admin is null || !BCrypt.Net.BCrypt.Verify(req.Password, admin.PasswordHash))
            return Unauthorized(new { message = "Invalid credentials." });

        admin.LastLoginAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();

        var (token, expiresAt) = _jwt.GenerateAdminToken(admin.Id, admin.Username, admin.Role);
        return Ok(new AuthResponse(token, expiresAt, new { admin.Id, admin.Username, admin.Role }));
    }
}
