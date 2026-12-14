using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NexGuard.API.Contracts;
using NexGuard.API.Security;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

/// <summary>Read-only view of the organization's audit trail. There is deliberately no endpoint that edits or deletes entries.</summary>
[ApiController]
[Route("api/audit-logs")]
[Authorize(Policy = Policies.CanAdminister)]
public sealed class AuditLogController(AppDbContext db) : ControllerBase
{
    /// <param name="action">Exact action (<c>member.removed</c>) or a prefix ending in a dot (<c>member.</c>).</param>
    /// <param name="before">Entry id to continue from (the previous page's <c>nextBefore</c>).</param>
    [HttpGet]
    public async Task<AuditPageDto> List([FromQuery] string? action, [FromQuery] long? before, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        var orgId = User.OrgId();
        limit = Math.Clamp(limit, 1, 100);
        var q = db.AuditLog.AsNoTracking().Where(e => e.OrganizationId == orgId);
        if (!string.IsNullOrWhiteSpace(action))
        {
            var a = action.Trim();
            q = a.EndsWith('.') ? q.Where(e => e.Action.StartsWith(a)) : q.Where(e => e.Action == a);
        }
        if (before is { } b) q = q.Where(e => e.Id < b);

        var rows = await q.OrderByDescending(e => e.Id).Take(limit + 1).ToListAsync(ct);
        var more = rows.Count > limit;
        var page = rows.Take(limit).Select(e => new AuditEntryDto(
            e.Id, DateTime.SpecifyKind(e.Timestamp, DateTimeKind.Utc), e.ActorEmail, e.Action, e.TargetType, e.TargetId, e.Detail, e.Ip)).ToList();
        return new AuditPageDto(page, more ? page[^1].Id : null);
    }
}
