using System.ComponentModel.DataAnnotations;
using dSecure.Domain;

namespace dSecure.API.Contracts;

public static class Limits
{
    public const int MinPasswordLength = 8;
    public const int MaxPasswordLength = 128;
}

// ---------- Auth ----------
public sealed record RegisterRequest(
    [Required, EmailAddress, MaxLength(254)] string Email,
    [Required, MinLength(Limits.MinPasswordLength), MaxLength(Limits.MaxPasswordLength)] string Password,
    [Required, MaxLength(120)] string DisplayName,
    [Required, MaxLength(120)] string OrganizationName);

/// <param name="MfaCode">Authenticator code or recovery code; required only when the account has MFA on.</param>
public sealed record LoginRequest(
    [Required, MaxLength(254)] string Email,
    [Required, MaxLength(Limits.MaxPasswordLength)] string Password,
    [MaxLength(32)] string? MfaCode = null);

/// <summary>Registration never signs the user in: they must verify their email first (unless verification is switched off).</summary>
public sealed record RegisterResponse(string Email, bool VerificationRequired);

public sealed record VerifyEmailRequest([Required, MaxLength(200)] string Token);

public sealed record ResendVerificationRequest([Required, EmailAddress, MaxLength(254)] string Email);

/// <param name="ImpersonatedBy">Set only in a support session: the super admin who is viewing this account.</param>
public sealed record UserDto(
    Guid Id, string Email, string DisplayName, Guid OrganizationId, string OrganizationName, OrgRole Role, bool MfaEnabled = false,
    bool IsSuperAdmin = false, string? ImpersonatedBy = null);

public sealed record AuthResponse(string AccessToken, DateTime ExpiresAt, UserDto User);

// ---------- Password ----------
public sealed record ForgotPasswordRequest([Required, EmailAddress, MaxLength(254)] string Email);

public sealed record ResetPasswordRequest(
    [Required, MaxLength(200)] string Token,
    [Required, MinLength(Limits.MinPasswordLength), MaxLength(Limits.MaxPasswordLength)] string NewPassword);

public sealed record ChangePasswordRequest(
    [Required, MaxLength(Limits.MaxPasswordLength)] string CurrentPassword,
    [Required, MinLength(Limits.MinPasswordLength), MaxLength(Limits.MaxPasswordLength)] string NewPassword);

// ---------- MFA ----------
/// <summary>The secret is shown once so it can be typed into an authenticator app; <paramref name="OtpAuthUri"/> is the same secret as a QR-code payload.</summary>
public sealed record MfaSetupResponse(string Secret, string OtpAuthUri);

public sealed record MfaEnableRequest([Required, MaxLength(32)] string Code);

/// <summary>Shown once. Each code works one time if the authenticator app is lost.</summary>
public sealed record MfaEnableResponse(IReadOnlyList<string> RecoveryCodes);

public sealed record MfaDisableRequest([Required, MaxLength(Limits.MaxPasswordLength)] string Password, [Required, MaxLength(32)] string Code);

// ---------- Sessions ----------
public sealed record SessionDto(Guid Id, string OrganizationName, string? Ip, string? UserAgent, DateTime SignedInAt, DateTime LastActiveAt, bool IsCurrent);

// ---------- Organizations ----------
public sealed record OrganizationSummaryDto(Guid Id, string Name, OrgRole Role, bool IsCurrent);

public sealed record OrganizationDto(Guid Id, string Name, DateTime CreatedAt, int MemberCount, int LogRetentionDays, bool LogRetentionIsDefault, int MaxLogRetentionDays);

/// <summary>Null resets the organization to the server default.</summary>
public sealed record LogRetentionRequest(int? Days);

public sealed record OrganizationNameRequest([Required, MaxLength(120)] string Name);

public sealed record SwitchOrganizationRequest(Guid OrganizationId);

// ---------- Members & invitations ----------
public sealed record MemberDto(Guid UserId, string Email, string DisplayName, OrgRole Role, DateTime JoinedAt, bool MfaEnabled);

public sealed record ChangeRoleRequest(OrgRole Role);

public sealed record CreateInvitationRequest([Required, EmailAddress, MaxLength(254)] string Email, OrgRole Role);

public sealed record InvitationDto(Guid Id, string Email, OrgRole Role, string InvitedBy, DateTime CreatedAt, DateTime ExpiresAt, bool Expired);

/// <summary>What the holder of an invitation link sees before accepting.</summary>
public sealed record InvitationPreviewDto(string OrganizationName, string Email, OrgRole Role, string InvitedBy, bool AccountExists);

public sealed record AcceptInvitationRequest([Required, MaxLength(200)] string Token);

public sealed record AcceptNewAccountInvitationRequest(
    [Required, MaxLength(200)] string Token,
    [Required, MaxLength(120)] string DisplayName,
    [Required, MinLength(Limits.MinPasswordLength), MaxLength(Limits.MaxPasswordLength)] string Password);

public sealed record AcceptInvitationResponse(Guid OrganizationId);

// ---------- Audit log ----------
public sealed record AuditEntryDto(long Id, DateTime Timestamp, string? ActorEmail, string Action, string? TargetType, string? TargetId, string? Detail, string? Ip);

/// <param name="NextBefore">Pass as <c>before</c> to get the next (older) page; null when there are no more.</param>
public sealed record AuditPageDto(IReadOnlyList<AuditEntryDto> Items, long? NextBefore);

// ---------- Applications ----------
public sealed record CreateApplicationRequest(
    [Required, MaxLength(120)] string Name,
    [MaxLength(500)] string? Description,
    AppEnvironment Environment,
    [MaxLength(60)] string? Technology,
    [MaxLength(500), Url] string? Url);

public sealed record ApplicationDto(
    Guid Id, string Name, string? Description, AppEnvironment Environment, string? Technology, string? Url,
    DateTime CreatedAt, DateTime? LastTelemetryAt, string Health, int ActiveKeyCount);

// ---------- API keys ----------
public sealed record CreateApiKeyRequest([Required, MaxLength(120)] string Name);

public sealed record ApiKeyDto(Guid Id, string Name, string Prefix, DateTime CreatedAt, DateTime? LastUsedAt, DateTime? RevokedAt);

/// <summary>The only response that ever contains the full key.</summary>
public sealed record CreatedApiKeyResponse(ApiKeyDto Key, string Secret);

// ---------- Ingestion ----------
public sealed class IngestLogsRequest
{
    [Required, MaxLength(1000)]
    public List<IngestLogItem> Logs { get; set; } = [];
}

public sealed class IngestLogItem
{
    public DateTime? Timestamp { get; set; }
    /// <summary>trace|debug|info|information|warn|warning|error|fatal|critical (case-insensitive). Defaults to Information.</summary>
    public string? Level { get; set; }
    [Required] public string Message { get; set; } = "";
    public string? Service { get; set; }
    public string? Host { get; set; }
    public string? Exception { get; set; }
    public string? TraceId { get; set; }
    public string? SpanId { get; set; }
    public Dictionary<string, object?>? Properties { get; set; }
}

public sealed record IngestResponse(int Accepted);

// ---------- Logs ----------
public sealed record LogDto(
    long Id, Guid ApplicationId, DateTime Timestamp, LogSeverity Level, string Message, string? Service, string? Host,
    string? Environment, string? Exception, string? TraceId, string? SpanId, System.Text.Json.JsonElement? Properties);

// ---------- Alerting ----------
public sealed record CreateChannelRequest(
    [Required, MaxLength(120)] string Name,
    ChannelType Type,
    [Required, MaxLength(2000)] string Url);

/// <summary>The destination URL is a secret and is never returned; only its host is shown.</summary>
public sealed record ChannelDto(Guid Id, string Name, ChannelType Type, string Destination, DateTime CreatedAt);

public sealed record ChannelTestResult(bool Ok, string? Error);

public sealed class AlertRuleRequest
{
    [Required, MaxLength(120)] public string Name { get; set; } = "";
    public Guid? ApplicationId { get; set; }
    public AlertSignal Signal { get; set; }
    public AlertSeverity Severity { get; set; } = AlertSeverity.Warning;
    [MaxLength(300)] public string? MetricName { get; set; }
    public MetricAggregation Aggregation { get; set; } = MetricAggregation.Avg;
    public LogSeverity? MinLogLevel { get; set; }
    [MaxLength(200)] public string? SearchText { get; set; }
    public AlertComparison Comparison { get; set; } = AlertComparison.GreaterThan;
    public double Threshold { get; set; }
    [Range(1, 1440)] public int WindowMinutes { get; set; } = 5;
    public bool Enabled { get; set; } = true;
    [MaxLength(20)] public List<Guid> ChannelIds { get; set; } = [];
    [Range(0, 10080)] public int RepeatSuppressMinutes { get; set; }
    [Range(0, 10080)] public int EscalateAfterMinutes { get; set; }
    [MaxLength(20)] public List<Guid> EscalationChannelIds { get; set; } = [];
}

public sealed record AlertRuleDto(
    Guid Id, Guid? ApplicationId, string Name, AlertSignal Signal, AlertSeverity Severity, string? MetricName,
    MetricAggregation Aggregation, LogSeverity? MinLogLevel, string? SearchText, AlertComparison Comparison, double Threshold,
    int WindowMinutes, bool Enabled, IReadOnlyList<Guid> ChannelIds, AlertState State, DateTime? StateSince,
    DateTime? LastEvaluatedAt, double? LastValue, string? LastError, DateTime CreatedAt,
    int RepeatSuppressMinutes, int EscalateAfterMinutes, IReadOnlyList<Guid> EscalationChannelIds);

public sealed record AlertEventDto(
    long Id, Guid? RuleId, string RuleName, AlertEventKind Kind, AlertSeverity Severity, double Value, double Threshold,
    string Message, Guid? IncidentId, DateTime Timestamp, DeliveryStatus DeliveryStatus, int Attempts, string? DeliveryError);

public sealed record IncidentDto(
    Guid Id, Guid? RuleId, string Title, AlertSeverity Severity, IncidentStatus Status, DateTime StartedAt,
    DateTime? AcknowledgedAt, DateTime? ResolvedAt, bool AutoResolved, Guid? AssignedToUserId, DateTime? EscalatedAt);

public sealed record AssignIncidentRequest(Guid? UserId);
