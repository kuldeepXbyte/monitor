using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Accounts;
using NexGuard.API.Contracts;
using NexGuard.API.Retention;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

[ApiController]
[Authorize]
public sealed class OrganizationsController(AppDbContext db, SessionService sessions, IAuditLog audit, IOptionsSnapshot<RetentionOptions> retention) : ControllerBase
{
    private const int MaxOrganizationsPerUser = 10;

    /// <summary>Every organization the caller belongs to (the "workspace switcher").</summary>
    [HttpGet("api/organizations")]
    public async Task<List<OrganizationSummaryDto>> Mine(CancellationToken ct)
    {
        var (userId, current) = (User.UserId(), User.OrgId());
        return await db.OrganizationMembers.AsNoTracking().Where(m => m.UserId == userId)
            .OrderBy(m => m.Organization!.Name)
            .Select(m => new OrganizationSummaryDto(m.OrganizationId, m.Organization!.Name, m.Role, m.OrganizationId == current))
            .ToListAsync(ct);
    }

    /// <summary>Creates another organization with the caller as its Owner. Switch to it with <c>POST /api/auth/switch-organization</c>.</summary>
    [HttpPost("api/organizations")]
    public async Task<ActionResult<OrganizationSummaryDto>> Create(OrganizationNameRequest req, CancellationToken ct)
    {
        var userId = User.UserId();
        if (await db.OrganizationMembers.CountAsync(m => m.UserId == userId, ct) >= MaxOrganizationsPerUser)
            return Conflict(new ProblemDetails { Status = 409, Title = $"An account can belong to at most {MaxOrganizationsPerUser} organizations." });

        // The free trial is once per sign-up (see AuthController.Register). Further organizations need a plan before they can be used,
        // otherwise anyone could chain trials by creating organizations.
        var org = new Organization { Name = req.Name.Trim(), Plan = PlanTier.Trial, PlanEndsAt = DateTime.UtcNow };
        db.Organizations.Add(org);
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = org.Id, UserId = userId, Role = OrgRole.Owner });
        audit.Record(org.Id, AuditActions.OrganizationCreated, "organization", org.Id.ToString(), org.Name);
        await db.SaveChangesAsync(ct);
        return Ok(new OrganizationSummaryDto(org.Id, org.Name, OrgRole.Owner, false));
    }

    [HttpGet("api/organization")]
    public async Task<ActionResult<OrganizationDto>> Current(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var org = await db.Organizations.AsNoTracking().Where(o => o.Id == orgId)
            .Select(o => new { o.Id, o.Name, o.CreatedAt, o.LogRetentionDays, o.LogRetentionMaxDays, o.Plan, Members = db.OrganizationMembers.Count(m => m.OrganizationId == o.Id) })
            .FirstOrDefaultAsync(ct);
        if (org is null) return NotFound();
        var r = retention.Value;
        return new OrganizationDto(org.Id, org.Name, org.CreatedAt, org.Members, r.EffectiveLogDays(org.LogRetentionDays, Billing.PlanCatalog.RetentionCap(org.Plan, org.LogRetentionMaxDays)), org.LogRetentionDays is null, r.CeilingDays(Billing.PlanCatalog.RetentionCap(org.Plan, org.LogRetentionMaxDays)));
    }

    /// <summary>How many days of logs this organization keeps (1 to the server maximum). Older logs are deleted by the background cleanup.</summary>
    [HttpPut("api/organization/log-retention")]
    [Authorize(Policy = Policies.CanAdminister)]
    public async Task<ActionResult<OrganizationDto>> SetLogRetention(LogRetentionRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == orgId, ct);
        if (org is null) return NotFound();

        var cap = Billing.PlanCatalog.RetentionCap(org.Plan, org.LogRetentionMaxDays);
        var max = retention.Value.CeilingDays(cap);
        if (req.Days is { } d && (d < 1 || d > max))
            return BadRequest(new ProblemDetails { Status = 400, Title = $"Log retention must be between 1 and {max} days." });

        var before = retention.Value.EffectiveLogDays(org.LogRetentionDays, cap);
        org.LogRetentionDays = req.Days;
        audit.Record(orgId, AuditActions.LogRetentionChanged, "organization", orgId.ToString(),
            $"{before} → {retention.Value.EffectiveLogDays(req.Days, cap)} days{(req.Days is null ? " (default)" : "")}");
        await db.SaveChangesAsync(ct);
        return await Current(ct);
    }

    [HttpPut("api/organization")]
    [Authorize(Policy = Policies.CanAdminister)]
    public async Task<ActionResult<OrganizationDto>> Rename(OrganizationNameRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == orgId, ct);
        if (org is null) return NotFound();

        var oldName = org.Name;
        org.Name = req.Name.Trim();
        audit.Record(orgId, AuditActions.OrganizationRenamed, "organization", orgId.ToString(), $"{oldName} → {org.Name}");
        await db.SaveChangesAsync(ct);
        return await Current(ct);
    }

    /// <summary>
    /// Moves the caller's session to another organization they belong to: the current session ends and a new one is issued
    /// for the target. Membership is checked on the server; the id alone grants nothing.
    /// </summary>
    [HttpPost("api/auth/switch-organization")]
    public async Task<ActionResult<AuthResponse>> Switch(SwitchOrganizationRequest req, CancellationToken ct)
    {
        var userId = User.UserId();
        var m = await db.OrganizationMembers.Include(x => x.Organization).Include(x => x.User)
            .FirstOrDefaultAsync(x => x.UserId == userId && x.OrganizationId == req.OrganizationId, ct);
        if (m?.User is null || m.Organization is null) return NotFound();

        if (await sessions.CurrentFamilyAsync(ct) is { } family) await sessions.RevokeFamilyAsync(family, ct);
        return await sessions.IssueAsync(m.User, m.Organization, m.Role, Guid.NewGuid(), ct);
    }
}
