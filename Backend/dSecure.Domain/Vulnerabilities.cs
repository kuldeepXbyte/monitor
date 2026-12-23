namespace dSecure.Domain;

public enum FindingSource { Dependency, Host, Endpoint }

/// <summary>Ignored is the user's choice and survives rescans; Resolved is set when the problem is no longer seen.</summary>
public enum FindingStatus { Open, Ignored, Resolved }

/// <summary>One weakness, merged by (organization, source, source id, fingerprint).</summary>
public class VulnerabilityFinding
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public FindingSource Source { get; set; }
    /// <summary>The dependency manifest, host or monitor it was found on.</summary>
    public Guid SourceId { get; set; }
    public string SourceName { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string Title { get; set; } = "";
    public SecuritySeverity Severity { get; set; }
    public string Detail { get; set; } = "";
    public string Remediation { get; set; } = "";
    public FindingStatus Status { get; set; }
    public DateTime FirstSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime? ResolvedAt { get; set; }
}

public sealed record PackageRef(string Ecosystem, string Name, string Version);

/// <summary>The packages of one uploaded lock/manifest file, rescanned daily.</summary>
public class DependencyManifest
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ApplicationId { get; set; }
    public string FileName { get; set; } = "";
    /// <summary>A JSON array of <see cref="PackageRef"/>.</summary>
    public string PackagesJson { get; set; } = "[]";
    public int PackageCount { get; set; }
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ScannedAt { get; set; }
    public string? ScanError { get; set; }
}
