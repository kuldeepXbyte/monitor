using Microsoft.EntityFrameworkCore;
using NexGuard.API.Billing;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Admin;

/// <summary>Enforcement of an organization's limits: its plan's, or the customer-specific override a super admin set. Each method returns a user-facing reason, or null when allowed.</summary>
public static class OrgLimits
{
    /// <param name="extra">Seats about to be used (e.g. 1 for a new invitation).</param>
    /// <param name="includePending">Count unexpired, unaccepted invitations as taken seats (when inviting, not when accepting).</param>
    public static async Task<string?> MemberLimitAsync(AppDbContext db, Guid orgId, bool includePending, CancellationToken ct)
    {
        var max = (await EffectiveAsync(db, orgId, ct)).Members;
        if (max is null) return null;
        var used = await db.OrganizationMembers.CountAsync(m => m.OrganizationId == orgId, ct);
        if (includePending)
        {
            var now = DateTime.UtcNow;
            used += await db.Invitations.CountAsync(i => i.OrganizationId == orgId && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now, ct);
        }
        return used >= max ? $"This organization has reached its limit of {max} members." : null;
    }

    public static async Task<string?> ApplicationLimitAsync(AppDbContext db, Guid orgId, CancellationToken ct)
    {
        var max = (await EffectiveAsync(db, orgId, ct)).Applications;
        if (max is null) return null;
        var used = await db.Applications.CountAsync(a => a.OrganizationId == orgId && !a.IsArchived, ct);
        return used >= max ? $"This organization has reached its limit of {max} applications." : null;
    }

    /// <summary>Called before a host is first created. Hosts already known are never refused (existing readings keep flowing).</summary>
    public static async Task<string?> HostLimitAsync(AppDbContext db, Guid orgId, CancellationToken ct)
    {
        var max = (await EffectiveAsync(db, orgId, ct)).Hosts;
        if (max is null) return null;
        var used = await db.InfraHosts.CountAsync(h => h.OrganizationId == orgId, ct);
        return used >= max ? $"This organization has reached its limit of {max} hosts. Upgrade the plan or remove a host." : null;
    }

    public static async Task<EffectiveLimits> EffectiveAsync(AppDbContext db, Guid orgId, CancellationToken ct)
    {
        var o = await db.Organizations.AsNoTracking().Where(x => x.Id == orgId)
            .Select(x => new { x.Plan, x.MaxMembers, x.MaxApplications, x.LogRetentionMaxDays }).FirstOrDefaultAsync(ct);
        return o is null ? new EffectiveLimits(0, 0, 0, null) : PlanCatalog.Effective(o.Plan, o.MaxMembers, o.MaxApplications, o.LogRetentionMaxDays);
    }
}
