using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using dSecure.API.Accounts;
using dSecure.API.Admin;
using dSecure.API.Contracts;
using dSecure.API.Retention;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

/// <summary>
/// Super admin: customers (users) and their organizations. Everything here crosses organization boundaries on purpose, so
/// the whole controller needs the SuperAdmin policy, and every change is written to the platform audit log in the same transaction.
/// </summary>
[ApiController]
[Route("api/admin")]
[Authorize(Policy = Policies.SuperAdmin)]
public sealed class AdminCustomersController(
    AppDbContext db, IPlatformAudit audit, IAuditLog orgAudit, SessionService sessions, TokenService tokens,
    IOptions<SuperAdminOptions> admin, IOptionsSnapshot<RetentionOptions> retention, IOptionsSnapshot<Billing.BillingOptions> billing) : ControllerBase
{
    private const int MaxPageSize = 100;

    // ------------------------------------------------------------------ organizations
    [HttpGet("organizations")]
    public async Task<PagedResult<AdminOrgDto>> Organizations(
        [FromQuery] string? search, [FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var q = db.Organizations.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            q = q.Where(o => o.Name.ToLower().Contains(term)
                             || db.OrganizationMembers.Any(m => m.OrganizationId == o.Id && m.Role == OrgRole.Owner && m.User!.Email.Contains(term)));
        }
        q = status?.ToLowerInvariant() switch
        {
            "suspended" => q.Where(o => o.SuspendedAt != null),
            "active" => q.Where(o => o.SuspendedAt == null),
            _ => q,
        };

        var total = await q.LongCountAsync(ct);
        var items = await ProjectOrgs(q.OrderByDescending(o => o.CreatedAt)).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<AdminOrgDto>(items, page, pageSize, total);
    }

    private IQueryable<AdminOrgDto> ProjectOrgs(IQueryable<Organization> q) => q.Select(o => new AdminOrgDto(
        o.Id, o.Name, o.CreatedAt,
        db.OrganizationMembers.Count(m => m.OrganizationId == o.Id),
        db.Applications.Count(a => a.OrganizationId == o.Id && !a.IsArchived),
        db.OrganizationMembers.Where(m => m.OrganizationId == o.Id && m.Role == OrgRole.Owner).OrderBy(m => m.JoinedAt).Select(m => m.User!.Email).FirstOrDefault(),
        db.ApiKeys.Where(k => k.OrganizationId == o.Id).Max(k => k.LastUsedAt),
        o.SuspendedAt, o.SuspendedReason, o.IsPlatform, o.Plan, o.PlanEndsAt));

    [HttpGet("organizations/{id:guid}")]
    public async Task<ActionResult<AdminOrgDetailDto>> Organization(Guid id, CancellationToken ct)
    {
        var org = await ProjectOrgs(db.Organizations.AsNoTracking().Where(o => o.Id == id)).FirstOrDefaultAsync(ct);
        if (org is null) return NotFound();
        var raw = await db.Organizations.AsNoTracking().Where(o => o.Id == id)
            .Select(o => new { o.MaxMembers, o.MaxApplications, o.LogRetentionMaxDays, o.LogRetentionDays, o.Plan }).FirstAsync(ct);
        var r = retention.Value;

        var members = await db.OrganizationMembers.AsNoTracking().Where(m => m.OrganizationId == id).OrderBy(m => m.JoinedAt)
            .Select(m => new AdminOrgMemberDto(m.UserId, m.User!.Email, m.User.DisplayName, m.Role, m.JoinedAt, m.User.DisabledAt != null, m.User.MfaEnabledAt != null))
            .ToListAsync(ct);
        var apps = await db.Applications.AsNoTracking().Where(a => a.OrganizationId == id).OrderByDescending(a => a.CreatedAt).Take(200)
            .Select(a => new AdminAppDto(a.Id, a.Name, a.Environment, a.IsArchived, a.CreatedAt,
                db.ApiKeys.Count(k => k.ApplicationId == a.Id && k.RevokedAt == null),
                db.ApiKeys.Where(k => k.ApplicationId == a.Id).Max(k => k.LastUsedAt)))
            .ToListAsync(ct);

        var since = DateTime.UtcNow.AddHours(-24);
        var usage = new AdminUsageDto(
            await db.Logs.LongCountAsync(l => l.OrganizationId == id && l.Timestamp >= since, ct),
            await db.Spans.LongCountAsync(s => s.OrganizationId == id && s.StartTime >= since, ct),
            await db.MetricPoints.LongCountAsync(p => p.OrganizationId == id && p.Timestamp >= since, ct));

        var activity = await db.AuditLog.AsNoTracking().Where(e => e.OrganizationId == id).OrderByDescending(e => e.Id).Take(20)
            .Select(e => new AuditEntryDto(e.Id, e.Timestamp, e.ActorEmail, e.Action, e.TargetType, e.TargetId, e.Detail, e.Ip)).ToListAsync(ct);

        var limits = new AdminOrgLimitsDto(raw.MaxMembers, raw.MaxApplications, raw.LogRetentionMaxDays,
            r.EffectiveLogDays(raw.LogRetentionDays, Billing.PlanCatalog.RetentionCap(raw.Plan, raw.LogRetentionMaxDays)), r.MaxDays);
        return new AdminOrgDetailDto(org, limits, members, apps, usage, activity);
    }

    [HttpPost("organizations/{id:guid}/suspend")]
    public async Task<IActionResult> Suspend(Guid id, ReasonRequest req, CancellationToken ct)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null) return NotFound();
        if (org.IsPlatform) return BadRequest(new ProblemDetails { Status = 400, Title = "The platform organization cannot be suspended." });
        org.SuspendedAt ??= DateTime.UtcNow;
        org.SuspendedReason = req.Reason.Trim();
        audit.Record(PlatformActions.OrgSuspended, "organization", id.ToString(), id, org.SuspendedReason);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("organizations/{id:guid}/unsuspend")]
    public async Task<IActionResult> Unsuspend(Guid id, CancellationToken ct)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null) return NotFound();
        org.SuspendedAt = null;
        org.SuspendedReason = null;
        audit.Record(PlatformActions.OrgUnsuspended, "organization", id.ToString(), id);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>
    /// Assign a plan after a sale (until a payment provider is wired in), extend a trial, or end access. Give either <c>days</c> (from now)
    /// or <c>endsAt</c>; neither = no end date. <c>Internal</c> is reserved for the platform organization.
    /// </summary>
    [HttpPut("organizations/{id:guid}/plan")]
    public async Task<IActionResult> SetPlan(Guid id, SetPlanRequest req, CancellationToken ct)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null) return NotFound();
        if (req.Plan == PlanTier.Internal != org.IsPlatform)
            return BadRequest(new ProblemDetails { Status = 400, Title = "The Internal plan belongs to the platform organization only." });
        if (req.Days is not null && req.EndsAt is not null)
            return BadRequest(new ProblemDetails { Status = 400, Title = "Give either days or endsAt, not both." });
        if (req.EndsAt is { } e && e.ToUniversalTime() > DateTime.UtcNow.AddYears(10))
            return BadRequest(new ProblemDetails { Status = 400, Title = "endsAt is too far in the future." });

        var now = DateTime.UtcNow;
        var ends = req.Plan == PlanTier.Internal ? null : req.Days is { } d ? now.AddDays(d) : req.EndsAt?.ToUniversalTime();
        if (req.Plan == PlanTier.Trial && ends is null)
            return BadRequest(new ProblemDetails { Status = 400, Title = "A trial needs an end date (days or endsAt)." });

        var before = $"{org.Plan} until {org.PlanEndsAt?.ToString("u") ?? "no end"}";
        org.Plan = req.Plan;
        org.PlanEndsAt = ends;
        audit.Record(PlatformActions.OrgPlanChanged, "organization", id.ToString(), id,
            $"{before} → {req.Plan} until {ends?.ToString("u") ?? "no end"}{(string.IsNullOrWhiteSpace(req.Note) ? "" : $" ({req.Note.Trim()})")}");
        orgAudit.Record(id, AuditActions.PlanChanged, "organization", id.ToString(), $"{req.Plan} until {ends?.ToString("u") ?? "no end"}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPut("organizations/{id:guid}/limits")]
    public async Task<IActionResult> SetLimits(Guid id, OrgLimitsRequest req, CancellationToken ct)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null) return NotFound();
        if (req.LogRetentionMaxDays > retention.Value.MaxDays)
            return BadRequest(new ProblemDetails { Status = 400, Title = $"The retention ceiling cannot exceed the server maximum of {retention.Value.MaxDays} days." });

        org.MaxMembers = req.MaxMembers;
        org.MaxApplications = req.MaxApplications;
        org.LogRetentionMaxDays = req.LogRetentionMaxDays;
        audit.Record(PlatformActions.OrgLimitsChanged, "organization", id.ToString(), id,
            $"members={req.MaxMembers?.ToString() ?? "none"} applications={req.MaxApplications?.ToString() ?? "none"} retentionCeiling={req.LogRetentionMaxDays?.ToString() ?? "none"}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ------------------------------------------------------------------ users
    [HttpPost("users")]
    public async Task<IActionResult> CreateUser(AdminCreateUserRequest req, CancellationToken ct)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            return Conflict(new ProblemDetails { Status = 409, Title = "An account with this email already exists." });

        if (req.OrganizationId is { } organizationId)
        {
            if (!await db.Organizations.AnyAsync(o => o.Id == organizationId, ct))
                return NotFound();
        }

        var user = new User
        {
            Email = email,
            DisplayName = req.DisplayName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password),
            EmailVerifiedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        if (req.OrganizationId is { } organizationId2)
            db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = organizationId2, UserId = user.Id, Role = req.Role });

        audit.Record(PlatformActions.UserCreated, "user", user.Id.ToString(), req.OrganizationId,
            $"{user.Email}{(req.OrganizationId is null ? "" : $" added to organization {req.OrganizationId}")}");
        await db.SaveChangesAsync(ct);
        return Ok(new { user.Id, user.Email });
    }

    [HttpPost("organizations")]
    public async Task<IActionResult> CreateOrganization(AdminCreateOrganizationRequest req, CancellationToken ct)
    {
        var owner = await db.Users.FirstOrDefaultAsync(u => u.Id == req.OwnerUserId, ct);
        if (owner is null) return BadNotFound("Owner user");
        var now = DateTime.UtcNow;
        var plan = req.Plan;
        if (plan == PlanTier.Internal) return BadRequest(new ProblemDetails { Status = 400, Title = "The Internal plan belongs to the platform organization only." });
        DateTime? endsAt = plan == PlanTier.Trial
            ? billing.Value.TrialEnd(now, req.TrialDays)
            : req.TrialDays is { } days ? now.AddDays(days) : null;
        var org = new Organization { Name = req.Name.Trim(), Plan = plan, PlanEndsAt = endsAt };
        db.Organizations.Add(org);
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = org.Id, UserId = owner.Id, Role = OrgRole.Owner });
        audit.Record(PlatformActions.OrgCreated, "organization", org.Id.ToString(), org.Id,
            $"{org.Name}; owner={owner.Email}; plan={plan}");
        await db.SaveChangesAsync(ct);
        return Ok(new { org.Id, org.Name });
    }

    [HttpPut("organizations/{id:guid}")]
    public async Task<IActionResult> EditOrganization(Guid id, AdminEditOrganizationRequest req, CancellationToken ct)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null) return NotFound();
        if (org.IsPlatform) return BadRequest(new ProblemDetails { Status = 400, Title = "The platform organization cannot be edited here." });
        var oldName = org.Name;
        org.Name = req.Name.Trim();
        audit.Record(PlatformActions.OrgEdited, "organization", id.ToString(), id, $"{oldName} → {org.Name}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("organizations/{id:guid}")]
    public async Task<IActionResult> DeleteOrganization(Guid id, CancellationToken ct)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct);
        if (org is null) return NotFound();
        if (org.IsPlatform) return BadRequest(new ProblemDetails { Status = 400, Title = "The platform organization cannot be deleted." });

        if (await db.Invoices.AnyAsync(i => i.OrganizationId == id, ct))
            return Conflict(new ProblemDetails { Status = 409, Title = "This organization has invoices, which are financial records. Suspend it instead." });

        var name = org.Name;
        await db.AlertEvents.Where(e => e.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.Incidents.Where(i => i.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.AlertRules.Where(r => r.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.NotificationChannels.Where(c => c.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.ApiKeys.Where(k => k.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.Logs.Where(l => l.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.Spans.Where(s => s.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.MetricPoints.Where(m => m.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.InfraSamples.Where(s => s.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.InfraHosts.Where(h => h.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.KubernetesClusters.Where(k => k.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.AuditLog.Where(e => e.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.Invitations.Where(i => i.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.OrganizationMembers.Where(m => m.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.Applications.Where(a => a.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.RefreshTokens.Where(t => t.OrganizationId == id).ExecuteDeleteAsync(ct);
        await db.Organizations.Where(o => o.Id == id).ExecuteDeleteAsync(ct);
        audit.Record(PlatformActions.OrgDeleted, "organization", id.ToString(), id, name);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private IActionResult BadNotFound(string type) => NotFound(new ProblemDetails { Status = 404, Title = $"{type} not found." });

    [HttpGet("users")]
    public async Task<PagedResult<AdminUserDto>> Users(
        [FromQuery] string? search, [FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 25, CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var q = db.Users.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            q = q.Where(u => u.Email.Contains(term) || u.DisplayName.ToLower().Contains(term));
        }
        q = status?.ToLowerInvariant() switch
        {
            "disabled" => q.Where(u => u.DisabledAt != null),
            "active" => q.Where(u => u.DisabledAt == null),
            "unverified" => q.Where(u => u.EmailVerifiedAt == null),
            "admin" => q.Where(u => u.IsSuperAdmin),
            _ => q,
        };

        var total = await q.LongCountAsync(ct);
        var items = await ProjectUsers(q.OrderByDescending(u => u.CreatedAt)).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<AdminUserDto>(items, page, pageSize, total);
    }

    private IQueryable<AdminUserDto> ProjectUsers(IQueryable<User> q) => q.Select(u => new AdminUserDto(
        u.Id, u.Email, u.DisplayName, u.CreatedAt, u.EmailVerifiedAt, u.DisabledAt, u.DisabledReason, u.MfaEnabledAt != null, u.IsSuperAdmin,
        db.OrganizationMembers.Count(m => m.UserId == u.Id),
        db.RefreshTokens.Where(t => t.UserId == u.Id).Max(t => (DateTime?)t.CreatedAt)));

    [HttpGet("users/{id:guid}")]
    public async Task<ActionResult<AdminUserDetailDto>> UserDetail(Guid id, CancellationToken ct)
    {
        var user = await ProjectUsers(db.Users.AsNoTracking().Where(u => u.Id == id)).FirstOrDefaultAsync(ct);
        if (user is null) return NotFound();
        var memberships = await db.OrganizationMembers.AsNoTracking().Where(m => m.UserId == id).OrderBy(m => m.JoinedAt)
            .Select(m => new AdminMembershipDto(m.OrganizationId, m.Organization!.Name, m.Role, m.Organization.SuspendedAt != null)).ToListAsync(ct);
        var now = DateTime.UtcNow;
        // Every refresh token that is still valid is the head of one live session (rotated ones are already revoked).
        var live = await db.RefreshTokens.AsNoTracking().Where(t => t.UserId == id && t.RevokedAt == null && t.ExpiresAt > now)
            .OrderByDescending(t => t.CreatedAt).Take(50)
            .Select(t => new AdminSessionDto(t.FamilyId, t.OrganizationId, t.CreatedAt, t.ExpiresAt, t.CreatedByIp, t.UserAgent)).ToListAsync(ct);
        return new AdminUserDetailDto(user, memberships, live);
    }

    private async Task<(User? User, IActionResult? Error)> FindManageableAsync(Guid id, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct);
        if (user is null) return (null, NotFound());
        if (user.IsSuperAdmin) return (null, BadRequest(new ProblemDetails { Status = 400, Title = "Super admin accounts are managed through server configuration, not here." }));
        return (user, null);
    }

    [HttpPost("users/{id:guid}/disable")]
    public async Task<IActionResult> Disable(Guid id, ReasonRequest req, CancellationToken ct)
    {
        var (user, error) = await FindManageableAsync(id, ct);
        if (user is null) return error!;
        user.DisabledAt ??= DateTime.UtcNow;
        user.DisabledReason = req.Reason.Trim();
        await sessions.RevokeAsync(user.Id, null, null, ct); // sign-in is blocked; the access token check also fails at once
        audit.Record(PlatformActions.UserDisabled, "user", id.ToString(), null, $"{user.Email}: {user.DisabledReason}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("users/{id:guid}/enable")]
    public async Task<IActionResult> Enable(Guid id, CancellationToken ct)
    {
        var (user, error) = await FindManageableAsync(id, ct);
        if (user is null) return error!;
        user.DisabledAt = null;
        user.DisabledReason = null;
        audit.Record(PlatformActions.UserEnabled, "user", id.ToString(), null, user.Email);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    /// <summary>Marks an address verified (support fixed a bounced email) or unverified (blocks sign-in until they verify again).</summary>
    [HttpPut("users/{id:guid}/verification")]
    public async Task<IActionResult> SetVerification(Guid id, VerificationRequest req, CancellationToken ct)
    {
        var (user, error) = await FindManageableAsync(id, ct);
        if (user is null) return error!;
        user.EmailVerifiedAt = req.Verified ? user.EmailVerifiedAt ?? DateTime.UtcNow : null;
        if (!req.Verified) await sessions.RevokeAsync(user.Id, null, null, ct);
        audit.Record(PlatformActions.UserVerificationChanged, "user", id.ToString(), null, $"{user.Email} → {(req.Verified ? "verified" : "unverified")}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("users/{id:guid}/revoke-sessions")]
    public async Task<IActionResult> RevokeSessions(Guid id, CancellationToken ct)
    {
        var (user, error) = await FindManageableAsync(id, ct);
        if (user is null) return error!;
        var ended = await sessions.RevokeAsync(user.Id, null, null, ct);
        audit.Record(PlatformActions.UserSessionsRevoked, "user", id.ToString(), null, $"{user.Email}: {ended} sessions");
        await db.SaveChangesAsync(ct);
        return Ok(new { revoked = ended });
    }

    [HttpPut("users/{id:guid}")]
    public async Task<IActionResult> EditUser(Guid id, AdminEditUserRequest req, CancellationToken ct)
    {
        var (user, error) = await FindManageableAsync(id, ct);
        if (user is null) return error!;
        var email = req.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Id != id && u.Email == email, ct))
            return Conflict(new ProblemDetails { Status = 409, Title = "Another account already uses this email." });
        var oldEmail = user.Email;
        user.Email = email;
        user.DisplayName = req.DisplayName.Trim();
        audit.Record(PlatformActions.UserEdited, "user", id.ToString(), null, $"{oldEmail} → {email}; name={user.DisplayName}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("users/{id:guid}")]
    public async Task<IActionResult> DeleteUser(Guid id, CancellationToken ct)
    {
        var (user, error) = await FindManageableAsync(id, ct);
        if (user is null) return error!;
        var email = user.Email;
        await db.EmailVerificationTokens.Where(t => t.UserId == id).ExecuteDeleteAsync(ct);
        await db.PasswordResetTokens.Where(t => t.UserId == id).ExecuteDeleteAsync(ct);
        await db.MfaRecoveryCodes.Where(c => c.UserId == id).ExecuteDeleteAsync(ct);
        await db.RefreshTokens.Where(t => t.UserId == id).ExecuteDeleteAsync(ct);
        await db.OrganizationMembers.Where(m => m.UserId == id).ExecuteDeleteAsync(ct);
        db.Users.Remove(user);
        audit.Record(PlatformActions.UserDeleted, "user", id.ToString(), null, email);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPut("users/{id:guid}/password")]
    public async Task<IActionResult> ResetPassword(Guid id, AdminPasswordResetRequest req, CancellationToken ct)
    {
        var (user, error) = await FindManageableAsync(id, ct);
        if (user is null) return error!;

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
        await sessions.RevokeAsync(user.Id, null, null, ct);
        audit.Record(PlatformActions.UserPasswordReset, "user", id.ToString(), null,
            $"{user.Email}: password reset by platform admin ({req.Reason.Trim()})");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ------------------------------------------------------------------ impersonation
    /// <summary>
    /// Opens a support session as <paramref name="id"/>: a short-lived, read-only access token with no refresh token, which names
    /// the super admin on every request. A written reason is required. The start is recorded in the platform audit log and in
    /// the customer organization's own audit log, so the customer can see it.
    /// </summary>
    [HttpPost("users/{id:guid}/impersonate")]
    public async Task<IActionResult> Impersonate(Guid id, ImpersonateRequest req, CancellationToken ct)
    {
        var (target, error) = await FindManageableAsync(id, ct);
        if (target is null) return error!;
        if (target.DisabledAt is not null) return BadRequest(new ProblemDetails { Status = 400, Title = "This account is disabled." });

        var memberships = db.OrganizationMembers.Include(m => m.Organization).Where(m => m.UserId == id);
        var membership = req.OrganizationId is { } orgId
            ? await memberships.FirstOrDefaultAsync(m => m.OrganizationId == orgId, ct)
            : await memberships.OrderBy(m => m.JoinedAt).FirstOrDefaultAsync(ct);
        if (membership?.Organization is null) return NotFound();

        var adminId = User.UserId();
        var adminUser = await db.Users.AsNoTracking().FirstAsync(u => u.Id == adminId, ct);
        var lifetime = TimeSpan.FromMinutes(Math.Clamp(admin.Value.ImpersonationMinutes, 1, 120));
        var (token, expires) = tokens.CreateImpersonationToken(target, membership.OrganizationId, membership.Role, adminUser, lifetime);

        var detail = $"{adminUser.Email} → {target.Email}: {req.Reason.Trim()}";
        audit.Record(PlatformActions.UserImpersonated, "user", id.ToString(), membership.OrganizationId, detail);
        orgAudit.Record(membership.OrganizationId, AuditActions.SupportAccess, "user", id.ToString(),
            $"Platform support ({adminUser.Email}) opened a read-only session as {target.Email}: {req.Reason.Trim()}",
            new AuditActor(adminUser.Id, adminUser.Email));
        await db.SaveChangesAsync(ct);

        return Ok(new AuthResponse(token, expires, SessionService.ToDto(target, membership.Organization, membership.Role) with { ImpersonatedBy = adminUser.Email }));
    }
}
