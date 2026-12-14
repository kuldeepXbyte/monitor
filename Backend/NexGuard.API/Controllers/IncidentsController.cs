using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NexGuard.API.Contracts;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

[ApiController]
[Route("api/incidents")]
[Authorize]
public sealed class IncidentsController(AppDbContext db) : ControllerBase
{
    /// <summary><paramref name="status"/> = Open, Acknowledged or Resolved; omitted = all.</summary>
    [HttpGet]
    public async Task<PagedResult<IncidentDto>> List([FromQuery] IncidentStatus? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var orgId = User.OrgId();
        page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.Incidents.AsNoTracking().Where(i => i.OrganizationId == orgId);
        if (status is not null) q = q.Where(i => i.Status == status);
        var total = await q.LongCountAsync(ct);
        var rows = await q.OrderByDescending(i => i.StartedAt).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<IncidentDto>(rows.Select(ToDto).ToList(), page, pageSize, total);
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<IncidentDto>> Get(Guid id, CancellationToken ct)
    {
        var i = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == User.OrgId(), ct);
        return i is null ? NotFound() : ToDto(i);
    }

    /// <summary>Open -> Acknowledged. Acknowledging an acknowledged incident is a no-op; a resolved one cannot be acknowledged.</summary>
    [HttpPost("{id:guid}/acknowledge")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<IncidentDto>> Acknowledge(Guid id, CancellationToken ct)
    {
        var i = await db.Incidents.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == User.OrgId(), ct);
        if (i is null) return NotFound();
        if (i.Status == IncidentStatus.Resolved) return Conflict(new ProblemDetails { Status = 409, Title = "The incident is already resolved." });
        if (i.Status == IncidentStatus.Open)
        {
            i.Status = IncidentStatus.Acknowledged;
            i.AcknowledgedAt = DateTime.UtcNow;
            i.AcknowledgedByUserId = User.UserId();
            await db.SaveChangesAsync(ct);
        }
        return ToDto(i);
    }

    /// <summary>Resolving an already resolved incident is a no-op. If the rule is still firing it stays firing; no new incident opens until it recovers and fires again.</summary>
    [HttpPost("{id:guid}/resolve")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<IncidentDto>> Resolve(Guid id, CancellationToken ct)
    {
        var i = await db.Incidents.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == User.OrgId(), ct);
        if (i is null) return NotFound();
        if (i.Status != IncidentStatus.Resolved)
        {
            i.Status = IncidentStatus.Resolved;
            i.ResolvedAt = DateTime.UtcNow;
            i.ResolvedByUserId = User.UserId();
            await db.SaveChangesAsync(ct);
        }
        return ToDto(i);
    }

    private static IncidentDto ToDto(Incident i) => new(
        i.Id, i.RuleId, i.Title, i.Severity, i.Status, DateTime.SpecifyKind(i.StartedAt, DateTimeKind.Utc),
        i.AcknowledgedAt is { } a ? DateTime.SpecifyKind(a, DateTimeKind.Utc) : null,
        i.ResolvedAt is { } r ? DateTime.SpecifyKind(r, DateTimeKind.Utc) : null,
        i.Status == IncidentStatus.Resolved && i.ResolvedByUserId is null);
}
