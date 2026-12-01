using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace TheAuthFit.API.Services;

public interface IJwtService
{
    (string token, DateTime expiresAt) GenerateCustomerToken(Guid userId, string phone);
    (string token, DateTime expiresAt) GenerateAdminToken(Guid adminId, string username, string role);

    /// <summary>Short-lived signed token proving one specific fact (e.g. "this phone passed OTP").</summary>
    string CreateProofToken(string purpose, IDictionary<string, string> data, TimeSpan lifetime);
    /// <summary>Returns the token's data if it's valid, unexpired and made for this purpose; otherwise null.</summary>
    IDictionary<string, string>? ReadProofToken(string token, string purpose);
}

/// <summary>
/// Two completely separate signing secrets/audiences for customer vs admin tokens, so a
/// leaked customer token can never be replayed against admin-only endpoints and vice versa.
/// Proof tokens (e.g. "this phone passed OTP") use a third key + audience, so they can
/// never be accepted as a login token either.
/// </summary>
public class JwtService : IJwtService
{
    private const string ProofAudience = "tfa-proof";
    private readonly IConfiguration _config;
    public JwtService(IConfiguration config) => _config = config;

    public (string, DateTime) GenerateCustomerToken(Guid userId, string phone)
    {
        var expiry = DateTime.UtcNow.AddMinutes(_config.GetValue<int>("Jwt:CustomerTokenExpiryMinutes", 1440));
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("phone", phone),
            new("scope", "customer")
        };
        return (Build(claims, _config["Jwt:CustomerSecret"]!, expiry), expiry);
    }

    public (string, DateTime) GenerateAdminToken(Guid adminId, string username, string role)
    {
        var expiry = DateTime.UtcNow.AddMinutes(_config.GetValue<int>("Jwt:AdminTokenExpiryMinutes", 120));
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, adminId.ToString()),
            new(ClaimTypes.Name, username),
            new(ClaimTypes.Role, role),
            new("scope", "admin")
        };
        return (Build(claims, _config["Jwt:AdminSecret"]!, expiry), expiry);
    }

    public string CreateProofToken(string purpose, IDictionary<string, string> data, TimeSpan lifetime)
    {
        var claims = data.Select(kv => new Claim(kv.Key, kv.Value)).ToList();
        claims.Add(new Claim("purpose", purpose));
        var token = new JwtSecurityToken(
            issuer: _config["Jwt:Issuer"],
            audience: ProofAudience,
            claims: claims,
            expires: DateTime.UtcNow.Add(lifetime),
            signingCredentials: new SigningCredentials(ProofKey(), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public IDictionary<string, string>? ReadProofToken(string token, string purpose)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        try
        {
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
            var principal = handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = _config["Jwt:Issuer"],
                ValidateAudience = true,
                ValidAudience = ProofAudience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = ProofKey(),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromMinutes(1)
            }, out _);

            var data = principal.Claims.GroupBy(c => c.Type).ToDictionary(g => g.Key, g => g.First().Value);
            return data.TryGetValue("purpose", out var p) && p == purpose ? data : null;
        }
        catch
        {
            return null;
        }
    }

    // Derived from the customer secret so no extra setting is needed, but a different key from the login one.
    private SymmetricSecurityKey ProofKey() =>
        new(Encoding.UTF8.GetBytes(_config["Jwt:CustomerSecret"]! + "|tfa-proof-v1"));

    private string Build(List<Claim> claims, string secret, DateTime expiry)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: _config["Jwt:Issuer"],
            audience: _config["Jwt:Audience"],
            claims: claims,
            expires: expiry,
            signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}