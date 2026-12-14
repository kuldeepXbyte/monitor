using Microsoft.EntityFrameworkCore;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Admin;

/// <summary>Enforcement of the per-organization limits a super admin can set. Each method returns a user-facing reason, or null when allowed.</summary>
public static class OrgLimits
{
    /// <param name="extra">Seats about to be used (e.g. 1 for a new invitation).</param>
    /// <param name="includePending">Count unexpired, unaccepted invitations as taken seats (when inviting, not when accepting).</param>
    public static async Task<string?> MemberLimitAsync(AppDbContext db, Guid orgId, bool includePending, CancellationToken ct)
    {
        var max = await db.Organizations.AsNoTracking().Where(o => o.Id == orgId).Select(o => o.MaxMembers).FirstOrDefaultAsync(ct);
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
        var max = await db.Organizations.AsNoTracking().Where(o => o.Id == orgId).Select(o => o.MaxApplications).FirstOrDefaultAsync(ct);
        if (max is null) return null;
        var used = await db.Applications.CountAsync(a => a.OrganizationId == orgId && !a.IsArchived, ct);
        return used >= max ? $"This organization has reached its limit of {max} applications." : null;
    }
}
