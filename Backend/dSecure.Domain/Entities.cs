namespace dSecure.Domain;

/// <summary>Ordered so that a higher value means more privilege.</summary>
public enum OrgRole { Viewer = 0, Developer = 1, Administrator = 2, Owner = 3 }

public enum LogSeverity { Trace = 0, Debug = 1, Information = 2, Warning = 3, Error = 4, Critical = 5 }

public enum AppEnvironment { Development = 0, Testing = 1, Staging = 2, Production = 3 }

public class Organization
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>How long logs are kept. Null = the server default (<c>Retention:DefaultLogDays</c>).</summary>
    public int? LogRetentionDays { get; set; }
    /// <summary>An administrator allowed telemetry summaries to be sent to the AI provider.</summary>
    public bool AiEnabled { get; set; }

    /// <summary>The internal organization that holds platform staff accounts. Excluded from customer counts.</summary>
    public bool IsPlatform { get; set; }
    /// <summary>Set by a super admin. While set, members cannot use the organization and its API keys are refused.</summary>
    public DateTime? SuspendedAt { get; set; }
    public string? SuspendedReason { get; set; }

    // Per-organization limits set by a super admin. Null = no limit beyond the server defaults.
    public int? MaxMembers { get; set; }
    public int? MaxApplications { get; set; }
    /// <summary>Lowers the ceiling the organization may choose for <see cref="LogRetentionDays"/>.</summary>
    public int? LogRetentionMaxDays { get; set; }

    /// <summary>What the organization has bought. New sign-ups start on <see cref="PlanTier.Trial"/>. The plan's limits apply unless a super admin override above is set.</summary>
    public PlanTier Plan { get; set; } = PlanTier.Trial;
    /// <summary>When the trial or paid period ends. Null = no end (paid until a super admin changes it, and the internal plan). After this the organization is locked until a plan is assigned.</summary>
    public DateTime? PlanEndsAt { get; set; }
}

public class User
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Always stored lower-cased.</summary>
    public string Email { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>Null until the user proves they own the address; login is refused before that.</summary>
    public DateTime? EmailVerifiedAt { get; set; }

    /// <summary>TOTP shared secret, encrypted with Data Protection. Set during MFA setup; only effective once <see cref="MfaEnabledAt"/> is set.</summary>
    public string? MfaSecretProtected { get; set; }
    /// <summary>Null = MFA off. When set, login needs an authenticator code (or a recovery code) in addition to the password.</summary>
    public DateTime? MfaEnabledAt { get; set; }
    /// <summary>Time step of the last accepted TOTP code, so the same code cannot be replayed.</summary>
    public long? MfaLastUsedStep { get; set; }
    /// <summary>Consecutive wrong MFA codes; reset on success. Reaching the limit sets <see cref="MfaLockedUntil"/>.</summary>
    public int MfaFailedAttempts { get; set; }
    public DateTime? MfaLockedUntil { get; set; }

    /// <summary>Platform operator. Granted only by server configuration (<c>SuperAdmin:Email</c>), never through the API.</summary>
    public bool IsSuperAdmin { get; set; }
    /// <summary>Set by a super admin: the user cannot sign in and every existing token stops working at once.</summary>
    public DateTime? DisabledAt { get; set; }
    public string? DisabledReason { get; set; }
}

public class OrganizationMember
{
    public Guid OrganizationId { get; set; }
    public Guid UserId { get; set; }
    public OrgRole Role { get; set; }
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;

    public Organization? Organization { get; set; }
    public User? User { get; set; }
}

/// <summary>A refresh token / session. Only the SHA-256 hash of the token is stored.</summary>
public class RefreshToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public Guid OrganizationId { get; set; }
    /// <summary>All tokens descended from one login share a family, so reuse of a rotated token revokes the whole chain.</summary>
    public Guid FamilyId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public string? CreatedByIp { get; set; }
    public string? UserAgent { get; set; }
}

public class Application
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public AppEnvironment Environment { get; set; } = AppEnvironment.Production;
    public string? Technology { get; set; }
    public string? Url { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastTelemetryAt { get; set; }
    public bool IsArchived { get; set; }

    public List<ApiKey> ApiKeys { get; set; } = [];
}

public class ApiKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ApplicationId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Non-secret leading characters of the key, shown in the UI so users can tell keys apart.</summary>
    public string Prefix { get; set; } = "";
    /// <summary>SHA-256 (hex) of the full key. The key itself is never stored.</summary>
    public string KeyHash { get; set; } = "";
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }

    public Application? Application { get; set; }
}

public class LogEntry
{
    public long Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ApplicationId { get; set; }
    public DateTime Timestamp { get; set; }
    public LogSeverity Level { get; set; }
    public string Message { get; set; } = "";
    public string? Service { get; set; }
    public string? Host { get; set; }
    public string? Environment { get; set; }
    public string? Exception { get; set; }
    public string? TraceId { get; set; }
    public string? SpanId { get; set; }
    /// <summary>Structured properties, serialised as a JSON object.</summary>
    public string? PropertiesJson { get; set; }
}
