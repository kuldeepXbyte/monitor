using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Billing;
using NexGuard.Infrastructure;

namespace NexGuard.API.Security;

public static class ApiKeys
{
    public const string Scheme = "ApiKey";
    public const string HeaderName = "X-API-Key";
    private const string KeyPrefix = "nxm_";

    /// <summary>Generates a new key. 256 bits of randomness, so a plain SHA-256 is a sound storage hash.</summary>
    public static (string Key, string Prefix, string Hash) Generate()
    {
        var key = KeyPrefix + TokenService.Base64Url(RandomNumberGenerator.GetBytes(32));
        return (key, key[..12], TokenService.Sha256Hex(key));
    }
}

/// <summary>Authenticates ingestion calls from monitored applications via the X-API-Key header.</summary>
public sealed class ApiKeyAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    AppDbContext db) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    // Avoid a write on every ingest call: only touch LastUsedAt when it is stale.
    private static readonly TimeSpan TouchInterval = TimeSpan.FromMinutes(1);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(ApiKeys.HeaderName, out var header) || string.IsNullOrWhiteSpace(header))
            return AuthenticateResult.NoResult();

        var hash = TokenService.Sha256Hex(header.ToString().Trim());
        var row = await db.ApiKeys
            .Where(k => k.KeyHash == hash)
            .Select(k => new { Key = k, k.Application, Org = db.Organizations.Where(o => o.Id == k.OrganizationId).Select(o => new { o.SuspendedAt, o.Plan, o.PlanEndsAt }).First() })
            .FirstOrDefaultAsync(Context.RequestAborted);
        var key = row?.Key;

        // One generic failure for unknown / revoked / archived / suspended / no valid plan so callers cannot probe which.
        if (row is null || key is null || key.RevokedAt is not null || key.Application is null || key.Application.IsArchived
            || row.Org.SuspendedAt is not null || PlanCatalog.IsExpired(row.Org.Plan, row.Org.PlanEndsAt, DateTime.UtcNow))
            return AuthenticateResult.Fail("Invalid API key.");

        var now = DateTime.UtcNow;
        if (key.LastUsedAt is null || now - key.LastUsedAt > TouchInterval)
        {
            key.LastUsedAt = now;
            await db.SaveChangesAsync(Context.RequestAborted);
        }

        var identity = new ClaimsIdentity(
        [
            new Claim(Claims.OrgId, key.OrganizationId.ToString()),
            new Claim(Claims.AppId, key.ApplicationId.ToString()),
            new Claim(Claims.Env, key.Application.Environment.ToString()),
        ], Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}
