using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using CutOptima.Application.Common.Interfaces;
using CutOptima.Domain.Entities;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CutOptima.Infrastructure.Security;

public sealed class JwtSettings
{
    public const string SectionName = "Jwt";
    public string SecretKey { get; set; } = string.Empty;
    public string Issuer { get; set; } = "CutOptima.Api";
    public string Audience { get; set; } = "CutOptima.Client";
    public int AccessTokenMinutes { get; set; } = 30;
    public int RefreshTokenDays { get; set; } = 7;

    private static readonly string[] ForbiddenExampleMarkers =
    [
        "CHANGE_ME",
        "REPLACE_ME",
        "YOUR_SECRET",
        "EXAMPLE",
        "CutOptimaDevJwtSecretKey",
        "CutOptimaSuperSecretJwtKey"
    ];

    public static void ValidateSecretKeyOrThrow(string? secretKey)
    {
        if (string.IsNullOrWhiteSpace(secretKey) || secretKey.Length < 32)
            throw new InvalidOperationException(
                "Jwt:SecretKey must be configured externally and be at least 32 characters long.");

        foreach (var marker in ForbiddenExampleMarkers)
        {
            if (secretKey.Contains(marker, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "Jwt:SecretKey must not use a known example or placeholder value. Provide a real key via environment variables or user secrets.");
        }
    }
}

public sealed class JwtTokenService(IOptions<JwtSettings> options) : IJwtTokenService
{
    private readonly JwtSettings _settings = options.Value;

    public (string AccessToken, DateTime ExpiresAtUtc) GenerateAccessToken(User user)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_settings.SecretKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var expires = DateTime.UtcNow.AddMinutes(_settings.AccessTokenMinutes);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.UniqueName, user.Username),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        var token = new JwtSecurityToken(
            issuer: _settings.Issuer,
            audience: _settings.Audience,
            claims: claims,
            expires: expires,
            signingCredentials: creds);

        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }

    public (string PlainToken, string TokenHash, DateTime ExpiresAtUtc) GenerateRefreshToken()
    {
        var randomBytes = RandomNumberGenerator.GetBytes(64);
        var plain = Convert.ToBase64String(randomBytes);
        var hash = HashToken(plain);
        var expires = DateTime.UtcNow.AddDays(_settings.RefreshTokenDays);
        return (plain, hash, expires);
    }

    public string HashToken(string plainToken)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(plainToken));
        return Convert.ToHexString(bytes);
    }
}
