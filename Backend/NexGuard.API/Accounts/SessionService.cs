using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Contracts;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Accounts;

/// <summary>
/// Creates, finds and revokes login sessions. A session is a refresh-token "family" (all tokens descended from one login);
/// the httpOnly cookie holds the newest token. Revoking a session stops it renewing; an access token already issued stays
/// valid until it expires (<c>Jwt:AccessTokenMinutes</c>, 15 by default).
/// </summary>
public sealed class SessionService(AppDbContext db, TokenService tokens, IOptions<JwtOptions> jwt, IConfiguration config, IHttpContextAccessor http)
{
    public const string RefreshCookie = "nxm_rt";
    private const string CookiePath = "/api/auth";

    private HttpContext Ctx => http.HttpContext ?? throw new InvalidOperationException("No active HTTP request.");

    public async Task<AuthResponse> IssueAsync(User user, Organization org, OrgRole role, Guid familyId, CancellationToken ct)
    {
        var (raw, hash) = TokenService.NewOpaqueToken();
        var expires = DateTime.UtcNow.AddDays(jwt.Value.RefreshTokenDays);
        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            OrganizationId = org.Id,
            FamilyId = familyId,
            TokenHash = hash,
            ExpiresAt = expires,
            CreatedByIp = Ctx.Connection.RemoteIpAddress?.ToString(),
            UserAgent = Truncate(Ctx.Request.Headers.UserAgent.ToString(), 300),
        });
        await db.SaveChangesAsync(ct);

        Ctx.Response.Cookies.Append(RefreshCookie, raw, new CookieOptions
        {
            HttpOnly = true,
            Secure = config.GetValue("Auth:SecureCookies", true),
            SameSite = SameSiteMode.Strict,
            Path = CookiePath,
            Expires = expires,
        });

        var (access, accessExpires) = tokens.CreateAccessToken(user, org.Id, role);
        return new AuthResponse(access, accessExpires, ToDto(user, org, role));
    }

    public static UserDto ToDto(User user, Organization org, OrgRole role) =>
        new(user.Id, user.Email, user.DisplayName, org.Id, org.Name, role, user.MfaEnabledAt is not null, user.IsSuperAdmin);

    public void ClearCookie() => Ctx.Response.Cookies.Delete(RefreshCookie, new CookieOptions { Path = CookiePath });

    /// <summary>The session of the request's refresh cookie, or null when there is no (valid) cookie.</summary>
    public async Task<Guid?> CurrentFamilyAsync(CancellationToken ct)
    {
        if (!Ctx.Request.Cookies.TryGetValue(RefreshCookie, out var raw) || string.IsNullOrEmpty(raw)) return null;
        var hash = TokenService.Sha256Hex(raw);
        return await db.RefreshTokens.Where(t => t.TokenHash == hash).Select(t => (Guid?)t.FamilyId).FirstOrDefaultAsync(ct);
    }

    /// <summary>Revokes sessions of one user, optionally sparing one session and/or limited to one organization. Returns how many were ended.</summary>
    public async Task<int> RevokeAsync(Guid userId, Guid? exceptFamily, Guid? organizationId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return await db.RefreshTokens
            .Where(t => t.UserId == userId && t.RevokedAt == null
                        && (exceptFamily == null || t.FamilyId != exceptFamily)
                        && (organizationId == null || t.OrganizationId == organizationId))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now), ct);
    }

    /// <summary>Ends one session (all its tokens).</summary>
    public Task<int> RevokeFamilyAsync(Guid familyId, CancellationToken ct) =>
        db.RefreshTokens.Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTime.UtcNow), ct);

    private static string? Truncate(string? s, int max) => string.IsNullOrEmpty(s) ? null : s.Length <= max ? s : s[..max];
}
