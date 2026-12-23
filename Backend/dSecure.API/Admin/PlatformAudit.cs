using System.Security.Claims;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Admin;

public static class PlatformActions
{
    public const string AdminCreated = "admin.created";
    public const string AdminPromoted = "admin.promoted";
    public const string AdminDemoted = "admin.demoted";
    public const string OrgSuspended = "org.suspended";
    public const string OrgUnsuspended = "org.unsuspended";
    public const string OrgLimitsChanged = "org.limits_changed";
    public const string InvoiceRaised = "invoice.raised";
    public const string InvoiceStatusChanged = "invoice.status_changed";
    public const string OrgPlanChanged = "org.plan_changed";
    public const string OrgCreated = "org.created";
    public const string OrgEdited = "org.edited";
    public const string OrgDeleted = "org.deleted";
    public const string UserCreated = "user.created";
    public const string UserEdited = "user.edited";
    public const string UserDeleted = "user.deleted";
    public const string UserDisabled = "user.disabled";
    public const string UserEnabled = "user.enabled";
    public const string UserVerificationChanged = "user.verification_changed";
    public const string UserSessionsRevoked = "user.sessions_revoked";
    public const string UserPasswordReset = "user.password_reset";
    public const string UserImpersonated = "user.impersonated";
    public const string MaintenanceChanged = "platform.maintenance_changed";
    public const string AnnouncementCreated = "announcement.created";
    public const string AnnouncementArchived = "announcement.archived";
}

/// <summary>Writes the super-admin audit trail. Like <c>IAuditLog</c>, it only adds a row; the caller's SaveChanges commits it with the change.</summary>
public interface IPlatformAudit
{
    void Record(string action, string? targetType = null, string? targetId = null, Guid? targetOrganizationId = null, string? detail = null);
}

public sealed class PlatformAudit(AppDbContext db, IHttpContextAccessor http) : IPlatformAudit
{
    public void Record(string action, string? targetType = null, string? targetId = null, Guid? targetOrganizationId = null, string? detail = null)
    {
        var ctx = http.HttpContext;
        var p = ctx?.User;
        Guid? actorId = p?.Identity?.IsAuthenticated == true && Guid.TryParse(p.FindFirstValue(Claims.UserId), out var id) ? id : null;
        db.PlatformAudit.Add(new PlatformAuditEntry
        {
            ActorUserId = actorId,
            ActorEmail = actorId is null ? null : p!.FindFirstValue("email"),
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            TargetOrganizationId = targetOrganizationId,
            Detail = detail is { Length: > 500 } ? detail[..500] : detail,
            Ip = ctx?.Connection.RemoteIpAddress?.ToString(),
        });
    }
}
