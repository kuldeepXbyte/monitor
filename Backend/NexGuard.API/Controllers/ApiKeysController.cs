using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NexGuard.API.Accounts;
using NexGuard.API.Contracts;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

[ApiController]
[Route("api/applications/{applicationId:guid}/api-keys")]
[Authorize]
public sealed class ApiKeysController(AppDbContext db, IAuditLog audit, ILogger<ApiKeysController> log) : ControllerBase
{
    private const int MaxActiveKeysPerApp = 10;

    [HttpGet]
    public async Task<ActionResult<List<ApiKeyDto>>> List(Guid applicationId, CancellationToken ct)
    {
        var orgId = User.OrgId();
        if (!await OwnsApp(orgId, applicationId, ct)) return NotFound();

        return await db.ApiKeys.AsNoTracking()
            .Where(k => k.OrganizationId == orgId && k.ApplicationId == applicationId)
            .OrderByDescending(k => k.CreatedAt)
            .Select(k => new ApiKeyDto(k.Id, k.Name, k.Prefix, k.CreatedAt, k.LastUsedAt, k.RevokedAt))
            .ToListAsync(ct);
    }

    /// <summary>Generates a key. The secret is returned in this response only and cannot be retrieved again.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<CreatedApiKeyResponse>> Create(Guid applicationId, CreateApiKeyRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        if (!await OwnsApp(orgId, applicationId, ct)) return NotFound();

        var active = await db.ApiKeys.CountAsync(k => k.ApplicationId == applicationId && k.RevokedAt == null, ct);
        if (active >= MaxActiveKeysPerApp)
            return Conflict(new ProblemDetails { Status = 409, Title = $"An application can have at most {MaxActiveKeysPerApp} active API keys. Revoke one first." });

        var (secret, prefix, hash) = ApiKeys.Generate();
        var key = new ApiKey
        {
            OrganizationId = orgId,
            ApplicationId = applicationId,
            Name = req.Name.Trim(),
            Prefix = prefix,
            KeyHash = hash,
            CreatedByUserId = User.UserId(),
        };
        db.ApiKeys.Add(key);
        audit.Record(orgId, AuditActions.ApiKeyCreated, "apikey", key.Id.ToString(), $"{key.Name} ({prefix}…)");
        await db.SaveChangesAsync(ct);

        log.LogInformation("API key {ApiKeyId} ({Prefix}) created for application {ApplicationId}", key.Id, prefix, applicationId);
        return Ok(new CreatedApiKeyResponse(ToDto(key), secret));
    }

    [HttpDelete("{keyId:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Revoke(Guid applicationId, Guid keyId, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var key = await db.ApiKeys.FirstOrDefaultAsync(
            k => k.Id == keyId && k.ApplicationId == applicationId && k.OrganizationId == orgId, ct);
        if (key is null) return NotFound();

        if (key.RevokedAt is null)
        {
            key.RevokedAt = DateTime.UtcNow;
            audit.Record(orgId, AuditActions.ApiKeyRevoked, "apikey", key.Id.ToString(), $"{key.Name} ({key.Prefix}…)");
            await db.SaveChangesAsync(ct);
            log.LogInformation("API key {ApiKeyId} revoked", key.Id);
        }
        return NoContent();
    }

    private Task<bool> OwnsApp(Guid orgId, Guid appId, CancellationToken ct) =>
        db.Applications.AnyAsync(a => a.Id == appId && a.OrganizationId == orgId && !a.IsArchived, ct);

    private static ApiKeyDto ToDto(ApiKey k) => new(k.Id, k.Name, k.Prefix, k.CreatedAt, k.LastUsedAt, k.RevokedAt);
}
