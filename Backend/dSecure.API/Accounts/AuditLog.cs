using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Accounts;

/// <summary>Every audited action. The value is what is stored and what the audit-log filter matches, so never rename one.</summary>
public static class AuditActions
{
    public const string Registered = "auth.registered";
    public const string Login = "auth.login";
    public const string PasswordChanged = "auth.password_changed";
    public const string PasswordReset = "auth.password_reset";
    public const string MfaEnabled = "auth.mfa_enabled";
    public const string MfaDisabled = "auth.mfa_disabled";
    public const string MfaLocked = "auth.mfa_locked";
    public const string SessionRevoked = "auth.session_revoked";
    public const string OrganizationCreated = "org.created";
    public const string OrganizationRenamed = "org.renamed";
    public const string LogRetentionChanged = "org.log_retention_changed";
    public const string PlanChanged = "org.plan_changed";
    public const string LogsExported = "logs.exported";
    public const string SupportAccess = "support.impersonation";
    public const string HostRemoved = "infra.host_removed";
    public const string ClusterRemoved = "infra.cluster_removed";
    public const string MemberInvited = "member.invited";
    public const string InvitationRevoked = "member.invitation_revoked";
    public const string InvitationAccepted = "member.invitation_accepted";
    public const string MemberRoleChanged = "member.role_changed";
    public const string MemberRemoved = "member.removed";
    public const string ApplicationCreated = "application.created";
    public const string ApplicationUpdated = "application.updated";
    public const string ApplicationArchived = "application.archived";
    public const string ApiKeyCreated = "apikey.created";
    public const string ApiKeyRevoked = "apikey.revoked";
    public const string ChannelCreated = "channel.created";
    public const string ChannelDeleted = "channel.deleted";
    public const string AlertRuleCreated = "alertrule.created";
    public const string AlertRuleUpdated = "alertrule.updated";
    public const string AlertRuleDeleted = "alertrule.deleted";
    public const string SecurityEventStatusChanged = "security.event_status_changed";
    public const string ThreatIndicatorAdded = "security.indicator_added";
    public const string ThreatIndicatorRemoved = "security.indicator_removed";
    public const string MonitorCreated = "monitor.created";
    public const string MonitorUpdated = "monitor.updated";
    public const string MonitorDeleted = "monitor.deleted";
    public const string IncidentAssigned = "incident.assigned";
    public const string FindingStatusChanged = "security.finding_status";
    public const string AiSettingChanged = "org.ai_setting";
}

/// <summary>
/// The one way features write audit entries. <see cref="Record"/> only adds a row to the current <see cref="AppDbContext"/>,
/// so the entry commits in the same <c>SaveChangesAsync</c> as the change it describes (no change without its entry).
/// </summary>
public interface IAuditLog
{
    /// <summary>Actor and IP come from the current request; pass <paramref name="actor"/> for flows that have no signed-in user.</summary>
    void Record(Guid organizationId, string action, string? targetType = null, string? targetId = null, string? detail = null, AuditActor? actor = null);

    /// <summary>For user-level events (password, MFA, sessions): one entry in every organization the user belongs to.</summary>
    Task RecordForUserAsync(User user, string action, string? detail, CancellationToken ct);
}

public readonly record struct AuditActor(Guid? UserId, string? Email);

public sealed class AuditLog(AppDbContext db, IHttpContextAccessor http) : IAuditLog
{
    public void Record(Guid organizationId, string action, string? targetType = null, string? targetId = null, string? detail = null, AuditActor? actor = null)
    {
        var ctx = http.HttpContext;
        var who = actor ?? FromPrincipal(ctx?.User);
        db.AuditLog.Add(new AuditLogEntry
        {
            OrganizationId = organizationId,
            ActorUserId = who.UserId,
            ActorEmail = who.Email,
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            Detail = detail is { Length: > 500 } ? detail[..500] : detail,
            Ip = ctx?.Connection.RemoteIpAddress?.ToString(),
        });
    }

    public async Task RecordForUserAsync(User user, string action, string? detail, CancellationToken ct)
    {
        var orgIds = await db.OrganizationMembers.Where(m => m.UserId == user.Id).Select(m => m.OrganizationId).ToListAsync(ct);
        foreach (var orgId in orgIds)
            Record(orgId, action, "user", user.Id.ToString(), detail, new AuditActor(user.Id, user.Email));
    }

    private static AuditActor FromPrincipal(ClaimsPrincipal? p) =>
        p?.Identity?.IsAuthenticated == true && Guid.TryParse(p.FindFirstValue(Claims.UserId), out var id)
            ? new AuditActor(id, p.FindFirstValue("email"))
            : default;
}
