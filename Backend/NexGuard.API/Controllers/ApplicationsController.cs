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
[Route("api/applications")]
[Authorize]
public sealed class ApplicationsController(AppDbContext db, IAuditLog audit, ILogger<ApplicationsController> log) : ControllerBase
{
    /// <summary>An application counts as "Receiving" if it sent telemetry in the last 5 minutes.</summary>
    internal static string Health(DateTime? lastTelemetryAt) =>
        lastTelemetryAt is null ? "NoData" : DateTime.UtcNow - lastTelemetryAt < TimeSpan.FromMinutes(5) ? "Healthy" : "Stale";

    [HttpGet]
    public async Task<ActionResult<List<ApplicationDto>>> List(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var rows = await db.Applications.AsNoTracking()
            .Where(a => a.OrganizationId == orgId && !a.IsArchived)
            .OrderBy(a => a.Name)
            .Select(a => new { App = a, Keys = a.ApiKeys.Count(k => k.RevokedAt == null) })
            .ToListAsync(ct);
        return rows.Select(r => ToDto(r.App, r.Keys)).ToList();
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ApplicationDto>> Get(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var row = await db.Applications.AsNoTracking()
            .Where(a => a.Id == id && a.OrganizationId == orgId && !a.IsArchived)
            .Select(a => new { App = a, Keys = a.ApiKeys.Count(k => k.RevokedAt == null) })
            .FirstOrDefaultAsync(ct);
        return row is null ? NotFound() : ToDto(row.App, row.Keys);
    }

    [HttpPost]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<ApplicationDto>> Create(CreateApplicationRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var name = req.Name.Trim();
        if (await db.Applications.AnyAsync(a => a.OrganizationId == orgId && a.Name == name && a.Environment == req.Environment && !a.IsArchived, ct))
            return Conflict(new ProblemDetails { Status = 409, Title = "An application with this name already exists in that environment." });
        if (await Admin.OrgLimits.ApplicationLimitAsync(db, orgId, ct) is { } limit)
            return Conflict(new ProblemDetails { Status = 409, Title = limit });

        var app = new Domain.Application
        {
            OrganizationId = orgId,
            Name = name,
            Description = req.Description?.Trim(),
            Environment = req.Environment,
            Technology = req.Technology?.Trim(),
            Url = req.Url?.Trim(),
        };
        db.Applications.Add(app);
        audit.Record(orgId, AuditActions.ApplicationCreated, "application", app.Id.ToString(), $"{app.Name} ({app.Environment})");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            return Conflict(new ProblemDetails { Status = 409, Title = "An application with this name already exists in that environment." });
        }
        log.LogInformation("Application {ApplicationId} created in organization {OrganizationId}", app.Id, orgId);
        return CreatedAtAction(nameof(Get), new { id = app.Id }, ToDto(app, 0));
    }

    /// <summary>Edits details and moves the application between environments (Development/Testing/Staging/Production).</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<ApplicationDto>> Update(Guid id, CreateApplicationRequest req, CancellationToken ct)
    {
        if (!Enum.IsDefined(req.Environment)) return BadRequest(new ProblemDetails { Status = 400, Title = "Unknown environment." });
        var orgId = User.OrgId();
        var app = await db.Applications.Include(a => a.ApiKeys)
            .FirstOrDefaultAsync(a => a.Id == id && a.OrganizationId == orgId && !a.IsArchived, ct);
        if (app is null) return NotFound();

        var name = req.Name.Trim();
        const string duplicate = "An application with this name already exists in that environment.";
        if (await db.Applications.AnyAsync(a => a.Id != id && a.OrganizationId == orgId && a.Name == name && a.Environment == req.Environment && !a.IsArchived, ct))
            return Conflict(new ProblemDetails { Status = 409, Title = duplicate });

        var before = $"{app.Name} ({app.Environment})";
        app.Name = name;
        app.Description = req.Description?.Trim();
        app.Environment = req.Environment;
        app.Technology = req.Technology?.Trim();
        app.Url = req.Url?.Trim();
        audit.Record(orgId, AuditActions.ApplicationUpdated, "application", id.ToString(), $"{before} → {app.Name} ({app.Environment})");
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return Conflict(new ProblemDetails { Status = 409, Title = duplicate }); }
        return ToDto(app, app.ApiKeys.Count(k => k.RevokedAt == null));
    }

    /// <summary>Archives the application and revokes its keys. Historical logs are kept until retention removes them.</summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Archive(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var app = await db.Applications.Include(a => a.ApiKeys)
            .FirstOrDefaultAsync(a => a.Id == id && a.OrganizationId == orgId && !a.IsArchived, ct);
        if (app is null) return NotFound();

        app.IsArchived = true;
        foreach (var k in app.ApiKeys.Where(k => k.RevokedAt is null)) k.RevokedAt = DateTime.UtcNow;
        audit.Record(orgId, AuditActions.ApplicationArchived, "application", id.ToString(), $"{app.Name} ({app.Environment})");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static ApplicationDto ToDto(Domain.Application a, int activeKeys) =>
        new(a.Id, a.Name, a.Description, a.Environment, a.Technology, a.Url, a.CreatedAt, a.LastTelemetryAt, Health(a.LastTelemetryAt), activeKeys);
}
