using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NexGuard.API.Accounts;
using NexGuard.API.Contracts;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

/// <summary>The signed-in user's own login sessions (one per device/browser sign-in). Always scoped to the caller's user id.</summary>
[ApiController]
[Route("api/auth/sessions")]
[Authorize]
public sealed class SessionsController(AppDbContext db, SessionService sessions, IAuditLog audit) : ControllerBase
{
    [HttpGet]
    public async Task<List<SessionDto>> List(CancellationToken ct)
    {
        var userId = User.UserId();
        var now = DateTime.UtcNow;
        var current = await sessions.CurrentFamilyAsync(ct);

        // Each live session has exactly one unrevoked token: the newest in its family.
        var live = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == userId && t.RevokedAt == null && t.ExpiresAt > now)
            .OrderByDescending(t => t.CreatedAt).ToListAsync(ct);
        var families = live.Select(t => t.FamilyId).ToList();
        var started = await db.RefreshTokens.AsNoTracking().Where(t => families.Contains(t.FamilyId))
            .GroupBy(t => t.FamilyId).Select(g => new { g.Key, At = g.Min(t => t.CreatedAt) }).ToDictionaryAsync(x => x.Key, x => x.At, ct);
        var orgIds = live.Select(t => t.OrganizationId).Distinct().ToList();
        var orgNames = await db.Organizations.AsNoTracking().Where(o => orgIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, o => o.Name, ct);

        return live.Select(t => new SessionDto(
            t.FamilyId, orgNames.GetValueOrDefault(t.OrganizationId, "—"), t.CreatedByIp, t.UserAgent,
            DateTime.SpecifyKind(started.GetValueOrDefault(t.FamilyId, t.CreatedAt), DateTimeKind.Utc),
            DateTime.SpecifyKind(t.CreatedAt, DateTimeKind.Utc), t.FamilyId == current)).ToList();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        var user = await db.Users.FirstAsync(u => u.Id == User.UserId(), ct);
        var ended = await db.RefreshTokens.Where(t => t.UserId == user.Id && t.FamilyId == id && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTime.UtcNow), ct);
        if (ended == 0) return NotFound(); // also what another user's session id looks like
        await audit.RecordForUserAsync(user, AuditActions.SessionRevoked, "One session ended", ct);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Ends every session except the one making this request.</summary>
    [HttpPost("revoke-others")]
    public async Task<IActionResult> RevokeOthers(CancellationToken ct)
    {
        var current = await sessions.CurrentFamilyAsync(ct);
        if (current is null) return BadRequest(new ProblemDetails { Status = 400, Title = "This request has no current session to keep." });
        var user = await db.Users.FirstAsync(u => u.Id == User.UserId(), ct);
        var ended = await sessions.RevokeAsync(user.Id, current, null, ct);
        if (ended > 0)
        {
            await audit.RecordForUserAsync(user, AuditActions.SessionRevoked, "All other sessions ended", ct);
            await db.SaveChangesAsync(ct);
        }
        return NoContent();
    }
}
