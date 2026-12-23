namespace dSecure.Domain;

public enum SecurityCategory
{
    BruteForce, SqlInjection, Xss, MaliciousRequest, UnauthorizedAccess, PrivilegeEscalation,
    Malware, Ransomware, Vulnerability, IpReputation, SuspiciousActivity,
}

public enum SecuritySeverity { Info, Low, Medium, High, Critical }

public enum SecurityEventStatus { Open, Acknowledged, Dismissed }

public enum IndicatorType { Ip, ProcessName }

/// <summary>One finding. Repeats of the same thing within a time bucket are merged (<see cref="Fingerprint"/>, <see cref="Count"/>).</summary>
public class SecurityEvent
{
    public long Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid? ApplicationId { get; set; }
    public SecurityCategory Category { get; set; }
    public SecuritySeverity Severity { get; set; }
    public SecurityEventStatus Status { get; set; } = SecurityEventStatus.Open;
    public string Title { get; set; } = "";
    /// <summary>What was seen, with passwords, tokens and keys masked.</summary>
    public string? Evidence { get; set; }
    public string? SourceIp { get; set; }
    /// <summary>The service or host the finding is about.</summary>
    public string? Resource { get; set; }
    public string? TraceId { get; set; }
    public string Fingerprint { get; set; } = "";
    public int Count { get; set; } = 1;
    public DateTime FirstSeen { get; set; }
    public DateTime LastSeen { get; set; }
}

/// <summary>A known-bad IP/network or process name: an organization's own, or (no organization) from a public feed.</summary>
public class ThreatIndicator
{
    public long Id { get; set; }
    public Guid? OrganizationId { get; set; }
    public IndicatorType Type { get; set; }
    public string Value { get; set; } = "";
    public string Source { get; set; } = "";
    public string? Note { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
