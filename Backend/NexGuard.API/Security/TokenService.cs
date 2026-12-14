using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using NexGuard.Domain;

namespace NexGuard.API.Security;

public sealed class JwtOptions
{
    public const string Section = "Jwt";
    public string Issuer { get; set; } = "nexguard";
    public string Audience { get; set; } = "nexguard-web";
    /// <summary>HMAC signing key. Must be supplied via configuration/secret store; at least 32 bytes.</summary>
    public string Key { get; set; } = "";
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 14;
}

public static class Claims
{
    public const string UserId = "sub";
    public const string OrgId = "org";
    public const string Role = "role";
    public const string AppId = "app";
    public const string Env = "env";
}

public sealed class TokenService(IOptions<JwtOptions> options)
{
    private readonly JwtOptions _o = options.Value;

    public (string Token, DateTime ExpiresAt) CreateAccessToken(User user, Guid organizationId, OrgRole role)
    {
        var expires = DateTime.UtcNow.AddMinutes(_o.AccessTokenMinutes);
        var creds = new SigningCredentials(SigningKey(_o), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            _o.Issuer, _o.Audience,
            claims:
            [
                new Claim(Claims.UserId, user.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, user.Email),
                new Claim(Claims.OrgId, organizationId.ToString()),
                new Claim(Claims.Role, role.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N")),
            ],
            expires: expires, signingCredentials: creds);
        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }

    /// <summary>Returns a fresh opaque refresh token (sent to the client) and its hash (stored).</summary>
    public static (string Raw, string Hash) NewOpaqueToken()
    {
        var raw = Base64Url(RandomNumberGenerator.GetBytes(48));
        return (raw, Sha256Hex(raw));
    }

    public static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static SymmetricSecurityKey SigningKey(JwtOptions o) => new(Encoding.UTF8.GetBytes(o.Key));
}
