using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Billing;
using NexGuard.API.Retention;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

public sealed record PlanLimitsDto(int? Members, int? Applications, int? Hosts, int? LogRetentionDays);
public sealed record PlanOfferDto(PlanTier Plan, string Name, PlanLimitsDto Limits);
public sealed record PlanUsageDto(int Members, int Applications, int Hosts);

/// <param name="Status">trial, active or expired.</param>
/// <param name="Limits">What applies to this organization right now (plan, or a super admin's override).</param>
public sealed record BillingDto(
    PlanTier Plan, string PlanName, PlanStatus Status, DateTime? EndsAt, int? DaysLeft, PlanLimitsDto Limits, PlanUsageDto Usage,
    IReadOnlyList<PlanOfferDto> Plans, string? ContactUrl);

/// <summary>
/// What plan the caller's organization is on, what it may use and how much it uses. Read-only: plans are assigned by a super admin
/// (<c>PUT /api/admin/organizations/{id}/plan</c>) until a payment provider is connected. Stays reachable when the plan has expired,
/// so the customer can see why they are locked out.
/// </summary>
[ApiController]
[Route("api/billing")]
[Authorize]
public sealed class BillingController(AppDbContext db, IOptions<BillingOptions> billing, IOptions<RetentionOptions> retention) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<BillingDto>> Get(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var o = await db.Organizations.AsNoTracking().Where(x => x.Id == orgId)
            .Select(x => new { x.Plan, x.PlanEndsAt, x.MaxMembers, x.MaxApplications, x.LogRetentionMaxDays }).FirstOrDefaultAsync(ct);
        if (o is null) return NotFound();

        var now = DateTime.UtcNow;
        var e = PlanCatalog.Effective(o.Plan, o.MaxMembers, o.MaxApplications, o.LogRetentionMaxDays);
        var retentionDays = e.LogRetentionCapDays is { } c ? Math.Min(c, retention.Value.MaxDays) : (int?)null;
        var usage = new PlanUsageDto(
            await db.OrganizationMembers.CountAsync(m => m.OrganizationId == orgId, ct),
            await db.Applications.CountAsync(a => a.OrganizationId == orgId && !a.IsArchived, ct),
            await db.InfraHosts.CountAsync(h => h.OrganizationId == orgId, ct));
        int? daysLeft = o.PlanEndsAt is { } end ? Math.Max(0, (int)Math.Ceiling((end - now).TotalDays)) : null;

        return new BillingDto(
            o.Plan, PlanCatalog.DisplayName(o.Plan), PlanCatalog.Status(o.Plan, o.PlanEndsAt, now), o.PlanEndsAt, daysLeft,
            new PlanLimitsDto(e.Members, e.Applications, e.Hosts, retentionDays), usage,
            PlanCatalog.ForSale.Select(p => { var l = PlanCatalog.Limits(p); return new PlanOfferDto(p, PlanCatalog.DisplayName(p), new PlanLimitsDto(l.Members, l.Applications, l.Hosts, l.LogRetentionDays)); }).ToList(),
            string.IsNullOrWhiteSpace(billing.Value.ContactUrl) ? null : billing.Value.ContactUrl);
    }
}
