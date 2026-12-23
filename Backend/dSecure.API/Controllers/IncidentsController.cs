using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Accounts;
using dSecure.API.Contracts;
using dSecure.API.Email;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

[ApiController]
[Route("api/incidents")]
[Authorize]
public sealed class IncidentsController(AppDbContext db, IAuditLog audit, IEmailService email) : ControllerBase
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
        if (Finished(i)) return Conflict(new ProblemDetails { Status = 409, Title = "The incident is already resolved." });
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
        if (!Finished(i))
        {
            i.Status = IncidentStatus.Resolved;
            i.ResolvedAt = DateTime.UtcNow;
            i.ResolvedByUserId = User.UserId();
            await db.SaveChangesAsync(ct);
        }
        return ToDto(i);
    }

    /// <summary>Someone is working on it: Open or Acknowledged -> Investigating.</summary>
    [HttpPost("{id:guid}/investigate")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<IncidentDto>> Investigate(Guid id, CancellationToken ct)
    {
        var i = await db.Incidents.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == User.OrgId(), ct);
        if (i is null) return NotFound();
        if (Finished(i)) return Conflict(new ProblemDetails { Status = 409, Title = "The incident is already resolved." });
        i.Status = IncidentStatus.Investigating;
        i.AcknowledgedAt ??= DateTime.UtcNow;
        i.AcknowledgedByUserId ??= User.UserId();
        await db.SaveChangesAsync(ct);
        return ToDto(i);
    }

    /// <summary>Resolved -> Closed: reviewed, nothing more to do.</summary>
    [HttpPost("{id:guid}/close")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<IncidentDto>> Close(Guid id, CancellationToken ct)
    {
        var i = await db.Incidents.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == User.OrgId(), ct);
        if (i is null) return NotFound();
        if (!Finished(i)) return Conflict(new ProblemDetails { Status = 409, Title = "Resolve the incident before closing it." });
        i.Status = IncidentStatus.Closed;
        await db.SaveChangesAsync(ct);
        return ToDto(i);
    }

    /// <summary>Assigns to a member of the organization (null = nobody) and emails them.</summary>
    [HttpPut("{id:guid}/assignee")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<IncidentDto>> Assign(Guid id, AssignIncidentRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var i = await db.Incidents.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == orgId, ct);
        if (i is null) return NotFound();
        if (req.UserId == i.AssignedToUserId) return ToDto(i);
        User? assignee = null;
        if (req.UserId is { } userId)
        {
            assignee = await db.OrganizationMembers.Where(m => m.OrganizationId == orgId && m.UserId == userId).Select(m => m.User).FirstOrDefaultAsync(ct);
            if (assignee is null) return BadRequest(new ProblemDetails { Status = 400, Title = "Choose a member of your organization." });
        }
        i.AssignedToUserId = assignee?.Id;
        audit.Record(orgId, AuditActions.IncidentAssigned, "incident", id.ToString(), $"{i.Title} -> {assignee?.Email ?? "nobody"}");
        if (assignee is not null && assignee.Id != User.UserId())
            email.Enqueue(new EmailRequest(assignee.Email, assignee.DisplayName, $"Incident assigned to you: {i.Title}",
                $"<p>You were assigned the incident <b>{System.Net.WebUtility.HtmlEncode(i.Title)}</b>.</p>",
                $"You were assigned the incident \"{i.Title}\".", DateTime.UtcNow.AddDays(1)));
        await db.SaveChangesAsync(ct);
        return ToDto(i);
    }

    private static bool Finished(Incident i) => i.Status is IncidentStatus.Resolved or IncidentStatus.Closed;

    private static IncidentDto ToDto(Incident i) => new(
        i.Id, i.RuleId, i.Title, i.Severity, i.Status, DateTime.SpecifyKind(i.StartedAt, DateTimeKind.Utc),
        i.AcknowledgedAt is { } a ? DateTime.SpecifyKind(a, DateTimeKind.Utc) : null,
        i.ResolvedAt is { } r ? DateTime.SpecifyKind(r, DateTimeKind.Utc) : null,
        Finished(i) && i.ResolvedByUserId is null, i.AssignedToUserId, i.EscalatedAt is { } x ? DateTime.SpecifyKind(x, DateTimeKind.Utc) : null);
}
