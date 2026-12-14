namespace NexGuard.Domain;

/// <summary>Single-use MFA recovery code. Only the SHA-256 hash is stored; the code is shown once when generated.</summary>
public class MfaRecoveryCode
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string CodeHash { get; set; } = "";
    public DateTime? UsedAt { get; set; }
}

/// <summary>An emailed invitation to join an organization with a given role. Only the token hash is stored.</summary>
public class Invitation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    /// <summary>Always lower-cased.</summary>
    public string Email { get; set; } = "";
    public OrgRole Role { get; set; }
    public string TokenHash { get; set; } = "";
    public Guid InvitedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? AcceptedAt { get; set; }
    /// <summary>Set when an admin revokes it or a newer invitation for the same address replaces it.</summary>
    public DateTime? RevokedAt { get; set; }
}

/// <summary>
/// Append-only record of an important account or administrative action. <see cref="Action"/> values are the constants in
/// <c>AuditActions</c>. There is no update or delete path in the API.
/// </summary>
public class AuditLogEntry
{
    public long Id { get; set; }
    public Guid OrganizationId { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public Guid? ActorUserId { get; set; }
    /// <summary>Copied at write time so the entry stays readable after the user is renamed or removed.</summary>
    public string? ActorEmail { get; set; }
    public string Action { get; set; } = "";
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    /// <summary>Short human-readable context (e.g. "Developer → Administrator"). Never a secret or token.</summary>
    public string? Detail { get; set; }
    public string? Ip { get; set; }
}
