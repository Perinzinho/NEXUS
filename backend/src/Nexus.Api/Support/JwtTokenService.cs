using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.IdentityModel.Tokens;
using Nexus.Domain.Entities;

namespace Nexus.Api.Support;

/// <summary>Chave efetiva usada para assinar tokens (vem de JWT_SECRET ou, em desenvolvimento, de uma chave efêmera).</summary>
public sealed record JwtSigningKey(string Value);

public static class JwtTokenService
{
    public const string Issuer = "nexus-api";
    public const string Audience = "nexus-dashboard";
    public const int TokenLifetimeHours = 12;

    public static (string Token, DateTime ExpiresAt) CreateToken(AdminUser user, string secret)
    {
        var now = DateTime.UtcNow;
        var expires = now.AddHours(TokenLifetimeHours);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Name, user.Name),
            new(ClaimTypes.Role, user.Role),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(Issuer, Audience, claims, notBefore: now.AddSeconds(-5), expires: expires, signingCredentials: credentials);
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }
}
