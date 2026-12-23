namespace dSecure.Domain;

public enum MonitorType { Http, Tcp, Ping, Dns }

public enum MonitorStatus { Pending, Up, Down }

/// <summary>An externally checked endpoint: website or API, TCP port, ping or DNS name.</summary>
public class UptimeMonitor
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = "";
    public MonitorType Type { get; set; }
    /// <summary>URL (Http), host:port (Tcp) or host name (Ping, Dns).</summary>
    public string Target { get; set; } = "";
    public int IntervalSeconds { get; set; } = 60;
    /// <summary>Http only; null = any 2xx or 3xx.</summary>
    public int? ExpectedStatus { get; set; }
    /// <summary>Http only: text the response must contain.</summary>
    public string? Keyword { get; set; }
    /// <summary>Failed checks in a row before it counts as down.</summary>
    public int FailureThreshold { get; set; } = 2;
    public bool Enabled { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public MonitorStatus Status { get; set; } = MonitorStatus.Pending;
    public DateTime? StatusSince { get; set; }
    public int ConsecutiveFailures { get; set; }
    public DateTime NextCheckAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastCheckedAt { get; set; }
    public double? LastLatencyMs { get; set; }
    public string? LastError { get; set; }
    public DateTime? CertExpiresAt { get; set; }
    public string? CertIssuer { get; set; }
    /// <summary>Last DNS answer (sorted addresses) and when it last changed.</summary>
    public string? DnsAnswer { get; set; }
    public DateTime? DnsChangedAt { get; set; }
}

public class MonitorResult
{
    public long Id { get; set; }
    public Guid MonitorId { get; set; }
    public Guid OrganizationId { get; set; }
    public DateTime Timestamp { get; set; }
    public bool Up { get; set; }
    public double? LatencyMs { get; set; }
    public string? Error { get; set; }
}
