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
    /// <summary>"1" when the user is the platform super admin (added from the database on every request, never trusted from the token).</summary>
    public const string SuperAdmin = "sa";
    /// <summary>"1" when the user has MFA enabled.</summary>
    public const string Mfa = "mfa";
    /// <summary>"1" when the token's organization is suspended.</summary>
    public const string Suspended = "susp";
    /// <summary>"1" when the token's organization has no valid plan (trial over or paid period ended).</summary>
    public const string PlanExpired = "plan_expired";
    /// <summary>Present only on support (impersonation) tokens: the super admin's user id and email.</summary>
    public const string Impersonator = "imp";
    public const string ImpersonatorEmail = "imp_email";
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

    /// <summary>
    /// A short-lived access token for <paramref name="target"/> issued to a super admin for support. Carries the admin's identity so the
    /// request gate can make it read-only and every request can be attributed; no refresh token exists for it.
    /// </summary>
    public (string Token, DateTime ExpiresAt) CreateImpersonationToken(User target, Guid organizationId, OrgRole role, User admin, TimeSpan lifetime)
    {
        var expires = DateTime.UtcNow.Add(lifetime);
        var creds = new SigningCredentials(SigningKey(_o), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            _o.Issuer, _o.Audience,
            claims:
            [
                new Claim(Claims.UserId, target.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Email, target.Email),
                new Claim(Claims.OrgId, organizationId.ToString()),
                new Claim(Claims.Role, role.ToString()),
                new Claim(Claims.Impersonator, admin.Id.ToString()),
                new Claim(Claims.ImpersonatorEmail, admin.Email),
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
