using System.ComponentModel.DataAnnotations;
using dSecure.API.Admin;
using dSecure.Domain;

namespace dSecure.API.Contracts;

// ---------- Super admin: who am I ----------
/// <param name="Allowed">True when the caller may use the admin API right now (super admin, and MFA if it is required).</param>
public sealed record AdminMeDto(bool IsSuperAdmin, bool MfaEnabled, bool MfaRequired, bool Allowed);

// ---------- Organizations ----------
public sealed record AdminOrgDto(
    Guid Id, string Name, DateTime CreatedAt, int Members, int Applications, string? OwnerEmail, DateTime? LastIngestAt,
    DateTime? SuspendedAt, string? SuspendedReason, bool IsPlatform, PlanTier Plan, DateTime? PlanEndsAt);

public sealed record AdminOrgLimitsDto(int? MaxMembers, int? MaxApplications, int? LogRetentionMaxDays, int LogRetentionDays, int ServerMaxLogRetentionDays);

public sealed record AdminOrgMemberDto(Guid UserId, string Email, string DisplayName, OrgRole Role, DateTime JoinedAt, bool Disabled, bool MfaEnabled);

public sealed record AdminAppDto(Guid Id, string Name, AppEnvironment Environment, bool Archived, DateTime CreatedAt, int ActiveKeys, DateTime? LastKeyUseAt);

public sealed record AdminUsageDto(long Logs, long Spans, long MetricPoints);

public sealed record AdminOrgDetailDto(
    AdminOrgDto Organization, AdminOrgLimitsDto Limits, IReadOnlyList<AdminOrgMemberDto> Members, IReadOnlyList<AdminAppDto> Applications,
    AdminUsageDto Usage24h, IReadOnlyList<AuditEntryDto> RecentActivity);

public sealed record ReasonRequest([Required, MinLength(5), MaxLength(500)] string Reason);

/// <summary>Null clears a limit. Lowering the retention ceiling below what the organization uses deletes older logs at the next cleanup.</summary>
public sealed record OrgLimitsRequest(
    [Range(1, 100_000)] int? MaxMembers, [Range(1, 100_000)] int? MaxApplications, [Range(1, 3650)] int? LogRetentionMaxDays);

/// <param name="Days">Plan runs this many days from now. Or give <paramref name="EndsAt"/>. Neither = no end date (paid plans only).</param>
public sealed record SetPlanRequest(PlanTier Plan, [Range(1, 3650)] int? Days, DateTime? EndsAt, [MaxLength(300)] string? Note);

// ---------- Users ----------
public sealed record AdminUserDto(
    Guid Id, string Email, string DisplayName, DateTime CreatedAt, DateTime? EmailVerifiedAt, DateTime? DisabledAt, string? DisabledReason,
    bool MfaEnabled, bool IsSuperAdmin, int Organizations, DateTime? LastActiveAt);

public sealed record AdminMembershipDto(Guid OrganizationId, string OrganizationName, OrgRole Role, bool OrganizationSuspended);

public sealed record AdminSessionDto(Guid FamilyId, Guid OrganizationId, DateTime CreatedAt, DateTime ExpiresAt, string? Ip, string? UserAgent);

public sealed record AdminUserDetailDto(AdminUserDto User, IReadOnlyList<AdminMembershipDto> Memberships, IReadOnlyList<AdminSessionDto> Sessions);

public sealed record VerificationRequest(bool Verified);

public sealed record AdminPasswordResetRequest(
    [Required, MinLength(Limits.MinPasswordLength), MaxLength(Limits.MaxPasswordLength)] string NewPassword,
    [Required, MinLength(5), MaxLength(500)] string Reason);

public sealed record AdminCreateUserRequest(
    [Required, EmailAddress, MaxLength(254)] string Email,
    [Required, MaxLength(120)] string DisplayName,
    [Required, MinLength(Limits.MinPasswordLength), MaxLength(Limits.MaxPasswordLength)] string Password,
    Guid? OrganizationId = null,
    OrgRole Role = OrgRole.Viewer);

public sealed record AdminCreateOrganizationRequest(
    [Required, MaxLength(120)] string Name,
    [Required] Guid OwnerUserId,
    PlanTier Plan = PlanTier.Trial,
    [Range(1, 3650)] int? TrialDays = null);

public sealed record AdminEditUserRequest(
    [Required, EmailAddress, MaxLength(254)] string Email,
    [Required, MaxLength(120)] string DisplayName);

public sealed record AdminEditOrganizationRequest(
    [Required, MaxLength(120)] string Name);

/// <param name="OrganizationId">Which of the user's organizations to open; omitted = their oldest membership.</param>
public sealed record ImpersonateRequest(Guid? OrganizationId, [Required, MinLength(10), MaxLength(500)] string Reason);

// ---------- Platform ----------
public sealed record DailyCountDto(DateTime Day, long Count);
public sealed record HourlyIngestDto(DateTime Hour, long Logs, long Spans, long MetricPoints);

public sealed record AdminOverviewDto(
    long Customers, long VerifiedCustomers, long DisabledCustomers, long NewCustomers7d, long NewCustomers30d,
    long Organizations, long ActiveOrganizations7d, long SuspendedOrganizations, long NewOrganizations30d,
    long OpenIncidents, long FiringRules, AdminUsageDto Ingestion24h,
    IReadOnlyList<DailyCountDto> CustomerGrowth, IReadOnlyList<DailyCountDto> OrganizationGrowth, IReadOnlyList<HourlyIngestDto> IngestionByHour);

public sealed record AdminUsageRowDto(Guid OrganizationId, string Name, bool Suspended, long Logs, long Spans, long MetricPoints, long Total);
public sealed record StorageRowDto(string Name, long Bytes);
public sealed record AdminUsageReportDto(int Hours, AdminUsageDto Totals, IReadOnlyList<AdminUsageRowDto> Organizations, IReadOnlyList<StorageRowDto> Storage, long DatabaseBytes);

/// <param name="Status">ok, degraded or down.</param>
public sealed record ComponentHealthDto(string Name, string Status, string? Detail);
public sealed record QueueDto(string Name, long Pending, long Failed, double? OldestPendingSeconds);
public sealed record AdminSystemDto(
    IReadOnlyList<ComponentHealthDto> Components, IReadOnlyList<WorkerSnapshot> Workers, IReadOnlyList<QueueDto> Queues,
    bool MaintenanceMode, string? MaintenanceMessage, DateTime ServerTime, double UptimeSeconds, string Environment, string Runtime);

public sealed record MaintenanceRequest(bool Enabled, [MaxLength(500)] string? Message);

public sealed record AnnouncementDto(
    Guid Id, string Title, string Body, AnnouncementSeverity Severity, DateTime StartsAt, DateTime? EndsAt, DateTime CreatedAt, string? CreatedBy, bool Archived);

public sealed record CreateAnnouncementRequest(
    [Required, MaxLength(150)] string Title, [Required, MaxLength(2000)] string Body, AnnouncementSeverity Severity, DateTime? StartsAt, DateTime? EndsAt);

public sealed record PlatformAuditEntryDto(
    long Id, DateTime Timestamp, string? ActorEmail, string Action, string? TargetType, string? TargetId, Guid? TargetOrganizationId, string? Detail, string? Ip);
public sealed record PlatformAuditPageDto(IReadOnlyList<PlatformAuditEntryDto> Items, long? NextBefore);
