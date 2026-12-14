using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NexGuard.API.Accounts;
using NexGuard.API.Contracts;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

/// <summary>Members of the caller's organization and their roles. The organization always comes from the token.</summary>
[ApiController]
[Route("api/members")]
[Authorize]
public sealed class MembersController(AppDbContext db, SessionService sessions, IAuditLog audit) : ControllerBase
{
    [HttpGet]
    public async Task<List<MemberDto>> List(CancellationToken ct)
    {
        var orgId = User.OrgId();
        return await db.OrganizationMembers.AsNoTracking().Where(m => m.OrganizationId == orgId)
            .OrderByDescending(m => m.Role).ThenBy(m => m.User!.DisplayName)
            .Select(m => new MemberDto(m.UserId, m.User!.Email, m.User.DisplayName, m.Role, m.JoinedAt, m.User.MfaEnabledAt != null))
            .ToListAsync(ct);
    }

    [HttpPut("{userId:guid}/role")]
    [Authorize(Policy = Policies.CanAdminister)]
    public async Task<IActionResult> ChangeRole(Guid userId, ChangeRoleRequest req, CancellationToken ct)
    {
        if (!Enum.IsDefined(req.Role)) return BadRequest(new ProblemDetails { Status = 400, Title = "Unknown role." });
        var orgId = User.OrgId();
        if (userId == User.UserId()) return BadRequest(new ProblemDetails { Status = 400, Title = "You cannot change your own role. Ask another owner or administrator." });

        await using var tx = await LockOrganizationAsync(orgId, ct);
        var member = await db.OrganizationMembers.Include(m => m.User).FirstOrDefaultAsync(m => m.OrganizationId == orgId && m.UserId == userId, ct);
        if (member is null) return NotFound();
        if (RolePolicy.Check(User.Role(), member.Role, req.Role) is { } denied) return StatusCode(403, new ProblemDetails { Status = 403, Title = denied });
        if (member.Role == req.Role) return NoContent();
        if (member.Role == OrgRole.Owner && await OtherOwnersAsync(orgId, userId, ct) == 0)
            return Conflict(new ProblemDetails { Status = 409, Title = "An organization must keep at least one owner." });

        var detail = $"{member.User?.Email}: {member.Role} → {req.Role}";
        member.Role = req.Role;
        audit.Record(orgId, AuditActions.MemberRoleChanged, "user", userId.ToString(), detail);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    /// <summary>Removes a member (or lets a non-owner leave) and ends their sessions in this organization.</summary>
    [HttpDelete("{userId:guid}")]
    [Authorize(Policy = Policies.CanAdminister)]
    public async Task<IActionResult> Remove(Guid userId, CancellationToken ct)
    {
        var orgId = User.OrgId();
        await using var tx = await LockOrganizationAsync(orgId, ct);
        var member = await db.OrganizationMembers.Include(m => m.User).FirstOrDefaultAsync(m => m.OrganizationId == orgId && m.UserId == userId, ct);
        if (member is null) return NotFound();
        if (RolePolicy.Check(User.Role(), member.Role, null) is { } denied) return StatusCode(403, new ProblemDetails { Status = 403, Title = denied });
        if (member.Role == OrgRole.Owner && await OtherOwnersAsync(orgId, userId, ct) == 0)
            return Conflict(new ProblemDetails { Status = 409, Title = "An organization must keep at least one owner." });

        db.OrganizationMembers.Remove(member);
        await sessions.RevokeAsync(userId, exceptFamily: null, organizationId: orgId, ct);
        audit.Record(orgId, AuditActions.MemberRemoved, "user", userId.ToString(), member.User?.Email);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return NoContent();
    }

    private Task<int> OtherOwnersAsync(Guid orgId, Guid exceptUserId, CancellationToken ct) =>
        db.OrganizationMembers.CountAsync(m => m.OrganizationId == orgId && m.Role == OrgRole.Owner && m.UserId != exceptUserId, ct);

    /// <summary>
    /// Row-locks the organization for the rest of the transaction, so two simultaneous role changes/removals cannot each see
    /// "another owner exists" and together leave the organization with none.
    /// </summary>
    private async Task<Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction> LockOrganizationAsync(Guid orgId, CancellationToken ct)
    {
        var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM organizations WHERE \"Id\" = {orgId} FOR UPDATE", ct);
        return tx;
    }
}
