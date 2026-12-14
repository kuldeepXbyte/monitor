namespace NexGuard.Domain;

/// <summary>
/// Append-only record of what super admins did (suspensions, impersonation, settings). Separate from the per-organization
/// audit log, which customers can read. Written in the same transaction as the change; there is no edit or delete path.
/// </summary>
public class PlatformAuditEntry
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public Guid? ActorUserId { get; set; }
    public string? ActorEmail { get; set; }
    public string Action { get; set; } = "";
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    /// <summary>The customer organization concerned, when there is one.</summary>
    public Guid? TargetOrganizationId { get; set; }
    public string? Detail { get; set; }
    public string? Ip { get; set; }
}

/// <summary>One row (Id = 1) of platform-wide switches.</summary>
public class PlatformSettings
{
    public int Id { get; set; } = 1;
    public bool MaintenanceMode { get; set; }
    public string? MaintenanceMessage { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public string? UpdatedBy { get; set; }
}

public enum AnnouncementSeverity { Info, Warning, Critical }

/// <summary>A message shown to every signed-in user between <see cref="StartsAt"/> and <see cref="EndsAt"/>.</summary>
public class Announcement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public AnnouncementSeverity Severity { get; set; } = AnnouncementSeverity.Info;
    public DateTime StartsAt { get; set; } = DateTime.UtcNow;
    public DateTime? EndsAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public string? CreatedBy { get; set; }
    public DateTime? ArchivedAt { get; set; }
}
