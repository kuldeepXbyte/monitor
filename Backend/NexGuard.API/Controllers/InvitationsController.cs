using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Accounts;
using NexGuard.API.Contracts;
using NexGuard.API.Email;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

/// <summary>
/// Team invitations. Administrators create/list/revoke them for their own organization (from the token). The invitee uses the
/// emailed one-time link: existing accounts accept while signed in as the invited address; new people create their account
/// from the link (the emailed token proves the address, so no separate verification email is needed).
/// </summary>
[ApiController]
[Route("api/invitations")]
public sealed class InvitationsController(
    AppDbContext db, IAuditLog audit, IEmailService email, IOptions<AppOptions> app, IOptions<AccountOptions> account,
    ILogger<InvitationsController> log) : ControllerBase
{
    private const int MaxPendingPerOrg = 100;
    private const string InvalidMessage = "This invitation is invalid, has expired or was already used.";

    [HttpGet]
    [Authorize(Policy = Policies.CanAdminister)]
    public async Task<List<InvitationDto>> List(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var now = DateTime.UtcNow;
        var rows = await db.Invitations.AsNoTracking()
            .Where(i => i.OrganizationId == orgId && i.AcceptedAt == null && i.RevokedAt == null)
            .OrderByDescending(i => i.CreatedAt)
            .Select(i => new
            {
                i.Id, i.Email, i.Role, i.CreatedAt, i.ExpiresAt,
                InvitedBy = db.Users.Where(u => u.Id == i.InvitedByUserId).Select(u => u.DisplayName).FirstOrDefault(),
            }).ToListAsync(ct);
        return rows.Select(i => new InvitationDto(i.Id, i.Email, i.Role, i.InvitedBy ?? "—", i.CreatedAt, i.ExpiresAt, i.ExpiresAt <= now)).ToList();
    }

    /// <summary>Invites an address. Inviting the same address again replaces the earlier invitation (this is also how you resend).</summary>
    [HttpPost]
    [Authorize(Policy = Policies.CanAdminister)]
    public async Task<ActionResult<InvitationDto>> Create(CreateInvitationRequest req, CancellationToken ct)
    {
        if (!Enum.IsDefined(req.Role)) return BadRequest(new ProblemDetails { Status = 400, Title = "Unknown role." });
        if (RolePolicy.Check(User.Role(), null, req.Role) is { } denied) return StatusCode(403, new ProblemDetails { Status = 403, Title = denied });

        var orgId = User.OrgId();
        var address = req.Email.Trim().ToLowerInvariant();
        if (await db.OrganizationMembers.AnyAsync(m => m.OrganizationId == orgId && m.User!.Email == address, ct))
            return Conflict(new ProblemDetails { Status = 409, Title = "That person is already a member of this organization." });

        if (await Admin.OrgLimits.MemberLimitAsync(db, orgId, includePending: true, ct) is { } limit)
            return Conflict(new ProblemDetails { Status = 409, Title = limit });

        var now = DateTime.UtcNow;
        if (await db.Invitations.CountAsync(i => i.OrganizationId == orgId && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now, ct) >= MaxPendingPerOrg)
            return Conflict(new ProblemDetails { Status = 409, Title = $"At most {MaxPendingPerOrg} invitations can be pending. Revoke some first." });

        await db.Invitations.Where(i => i.OrganizationId == orgId && i.Email == address && i.AcceptedAt == null && i.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.RevokedAt, now), ct);

        var days = Math.Max(1, account.Value.InvitationDays);
        var (raw, hash) = TokenService.NewOpaqueToken();
        var invitation = new Invitation
        {
            OrganizationId = orgId, Email = address, Role = req.Role, TokenHash = hash,
            InvitedByUserId = User.UserId(), ExpiresAt = now.AddDays(days),
        };
        db.Invitations.Add(invitation);

        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == orgId, ct);
        var inviter = await db.Users.AsNoTracking().FirstAsync(u => u.Id == User.UserId(), ct);
        var (subject, html, text) = EmailTemplates.Invitation(org.Name, inviter.DisplayName, req.Role.ToString(), app.Value.LinkTo("accept-invite", raw), days);
        email.Enqueue(new EmailRequest(address, null, subject, html, text, invitation.ExpiresAt));
        audit.Record(orgId, AuditActions.MemberInvited, "invitation", invitation.Id.ToString(), $"{address} as {req.Role}");
        await db.SaveChangesAsync(ct);

        log.LogInformation("Invitation {InvitationId} created in organization {OrganizationId}", invitation.Id, orgId);
        return Ok(new InvitationDto(invitation.Id, address, req.Role, inviter.DisplayName, invitation.CreatedAt, invitation.ExpiresAt, false));
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.CanAdminister)]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var invitation = await db.Invitations.FirstOrDefaultAsync(i => i.Id == id && i.OrganizationId == orgId && i.AcceptedAt == null && i.RevokedAt == null, ct);
        if (invitation is null) return NotFound();
        // An Administrator may not cancel an Owner invitation sent by an Owner (same rule as creating one).
        if (RolePolicy.Check(User.Role(), null, invitation.Role) is { } denied) return StatusCode(403, new ProblemDetails { Status = 403, Title = denied });

        invitation.RevokedAt = DateTime.UtcNow;
        audit.Record(orgId, AuditActions.InvitationRevoked, "invitation", id.ToString(), invitation.Email);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>What the link is for, so the page can show "Join Acme as Developer". Anonymous: the token is the credential.</summary>
    [HttpGet("preview")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<ActionResult<InvitationPreviewDto>> Preview([FromQuery] string token, CancellationToken ct)
    {
        var invitation = await FindUsableAsync(token, ct);
        if (invitation is null) return NotFound(new ProblemDetails { Status = 404, Title = InvalidMessage });
        var org = await db.Organizations.AsNoTracking().FirstAsync(o => o.Id == invitation.OrganizationId, ct);
        var inviter = await db.Users.AsNoTracking().Where(u => u.Id == invitation.InvitedByUserId).Select(u => u.DisplayName).FirstOrDefaultAsync(ct);
        var exists = await db.Users.AnyAsync(u => u.Email == invitation.Email, ct);
        return new InvitationPreviewDto(org.Name, invitation.Email, invitation.Role, inviter ?? "A teammate", exists);
    }

    /// <summary>Accept while signed in. The signed-in account's address must be the invited one.</summary>
    [HttpPost("accept")]
    [Authorize]
    public async Task<ActionResult<AcceptInvitationResponse>> Accept(AcceptInvitationRequest req, CancellationToken ct)
    {
        var invitation = await FindUsableAsync(req.Token, ct);
        if (invitation is null) return BadRequest(new ProblemDetails { Status = 400, Title = InvalidMessage });
        var user = await db.Users.FirstAsync(u => u.Id == User.UserId(), ct);
        if (user.Email != invitation.Email)
            return StatusCode(403, new ProblemDetails { Status = 403, Title = "This invitation was sent to a different email address. Sign in with that account." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await ClaimAsync(invitation, ct)) return BadRequest(new ProblemDetails { Status = 400, Title = InvalidMessage });
        var alreadyMember = await db.OrganizationMembers.AnyAsync(m => m.OrganizationId == invitation.OrganizationId && m.UserId == user.Id, ct);
        if (!alreadyMember && await Admin.OrgLimits.MemberLimitAsync(db, invitation.OrganizationId, includePending: false, ct) is { } limit)
            return Conflict(new ProblemDetails { Status = 409, Title = limit });
        if (!alreadyMember)
            db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = invitation.OrganizationId, UserId = user.Id, Role = invitation.Role });
        audit.Record(invitation.OrganizationId, AuditActions.InvitationAccepted, "user", user.Id.ToString(), $"{user.Email} as {invitation.Role}");
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new AcceptInvitationResponse(invitation.OrganizationId);
    }

    /// <summary>Accept without an account: creates it (verified, because the emailed token proves the address) and the membership.</summary>
    [HttpPost("accept-new-account")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> AcceptWithNewAccount(AcceptNewAccountInvitationRequest req, CancellationToken ct)
    {
        var invitation = await FindUsableAsync(req.Token, ct);
        if (invitation is null) return BadRequest(new ProblemDetails { Status = 400, Title = InvalidMessage });
        if (await db.Users.AnyAsync(u => u.Email == invitation.Email, ct))
            return Conflict(new ProblemDetails { Status = 409, Title = "An account with this email already exists. Sign in to accept the invitation." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await ClaimAsync(invitation, ct)) return BadRequest(new ProblemDetails { Status = 400, Title = InvalidMessage });
        if (await Admin.OrgLimits.MemberLimitAsync(db, invitation.OrganizationId, includePending: false, ct) is { } limit)
            return Conflict(new ProblemDetails { Status = 409, Title = limit });
        var user = new User
        {
            Email = invitation.Email,
            DisplayName = req.DisplayName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password),
            EmailVerifiedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = invitation.OrganizationId, UserId = user.Id, Role = invitation.Role });
        audit.Record(invitation.OrganizationId, AuditActions.InvitationAccepted, "user", user.Id.ToString(), $"{user.Email} as {invitation.Role} (new account)",
            new AuditActor(user.Id, user.Email));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) // lost a race on the unique email index
        {
            return Conflict(new ProblemDetails { Status = 409, Title = "An account with this email already exists. Sign in to accept the invitation." });
        }
        await tx.CommitAsync(ct);
        return NoContent();
    }

    private async Task<Invitation?> FindUsableAsync(string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var hash = TokenService.Sha256Hex(token.Trim());
        var now = DateTime.UtcNow;
        return await db.Invitations.AsNoTracking()
            .FirstOrDefaultAsync(i => i.TokenHash == hash && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now, ct);
    }

    /// <summary>Marks the invitation used, atomically, so two simultaneous accepts cannot both succeed.</summary>
    private async Task<bool> ClaimAsync(Invitation invitation, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return await db.Invitations.Where(i => i.Id == invitation.Id && i.AcceptedAt == null && i.RevokedAt == null && i.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.AcceptedAt, now), ct) == 1;
    }
}
