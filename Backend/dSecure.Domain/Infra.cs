namespace dSecure.Domain;

/// <summary>
/// A monitored server (or VM / container host), reported by the dSecure host agent. Unique per organization + application + name.
/// The top block is the latest reading (kept on the row so lists and the dashboard need no time-series query); the full
/// detail of the latest report is in <see cref="SnapshotJson"/> (a serialized <see cref="HostSnapshot"/>).
/// </summary>
public class InfraHost
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ApplicationId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Windows, Linux or Other.</summary>
    public string Platform { get; set; } = "Other";
    public string? OsDescription { get; set; }
    public string? Architecture { get; set; }
    public int CpuCores { get; set; }
    public long MemoryTotalBytes { get; set; }
    public string? IpAddress { get; set; }
    public string? AgentVersion { get; set; }
    /// <summary>Seconds between reports; a host is "down" after three missed reports (at least 90 s).</summary>
    public int IntervalSeconds { get; set; } = 30;
    public DateTime FirstSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;

    public double CpuPercent { get; set; }
    public double MemoryPercent { get; set; }
    public double SwapPercent { get; set; }
    /// <summary>Used percent of the fullest disk.</summary>
    public double DiskMaxPercent { get; set; }
    public double NetRxBytesPerSec { get; set; }
    public double NetTxBytesPerSec { get; set; }
    public double? Load1 { get; set; }
    public long UptimeSeconds { get; set; }
    public int ProcessCount { get; set; }
    public string? SnapshotJson { get; set; }
}

/// <summary>One reading of a host, for charts, alert windows and uptime. Pruned by <c>Retention:InfraSampleDays</c>.</summary>
public class InfraSample
{
    public long Id { get; set; }
    public Guid HostId { get; set; }
    public Guid OrganizationId { get; set; }
    public DateTime Timestamp { get; set; }
    public double CpuPercent { get; set; }
    public double MemoryPercent { get; set; }
    public double SwapPercent { get; set; }
    public double DiskMaxPercent { get; set; }
    public double NetRxBytesPerSec { get; set; }
    public double NetTxBytesPerSec { get; set; }
    public double? Load1 { get; set; }
    public int ProcessCount { get; set; }
}

/// <summary>A Kubernetes cluster, reported by an agent running inside it. Only the latest snapshot is kept.</summary>
public class KubernetesCluster
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid ApplicationId { get; set; }
    public string Name { get; set; } = "";
    public string? Version { get; set; }
    public int IntervalSeconds { get; set; } = 60;
    public DateTime FirstSeenAt { get; set; } = DateTime.UtcNow;
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    public int NodeCount { get; set; }
    public int NodesReady { get; set; }
    public int PodCount { get; set; }
    public int PodsUnhealthy { get; set; }
    /// <summary>A serialized <see cref="KubernetesSnapshot"/>.</summary>
    public string? SnapshotJson { get; set; }
}

// ---------- the parts of a report that are stored as JSON and also sent by the agent ----------

public sealed record DiskInfo(string Mount, string? FileSystem, long TotalBytes, long UsedBytes);
public sealed record NicInfo(string Name, double RxBytesPerSec, double TxBytesPerSec, long Errors);
public sealed record ProcessInfo(int Pid, string Name, double CpuPercent, long MemoryBytes, string? User);
/// <param name="Status">Running, Stopped or Unknown.</param>
public sealed record ServiceInfo(string Name, string Status, string? Detail);
/// <param name="Kind">tcp or http.</param>
public sealed record CheckInfo(string Name, string Kind, string Target, bool Up, double? LatencyMs, string? Error);
/// <param name="State">running, exited, paused, restarting, created, dead…</param>
public sealed record ContainerInfo(
    string Id, string Name, string Image, string State, string? Status, double CpuPercent, long MemoryBytes, long MemoryLimitBytes,
    double NetRxBytesPerSec, double NetTxBytesPerSec, int RestartCount);

/// <summary>Everything about the latest report that is not a plain number on <see cref="InfraHost"/>. Null list = the agent does not collect it.</summary>
public sealed record HostSnapshot(
    IReadOnlyList<DiskInfo> Disks, IReadOnlyList<NicInfo> Interfaces, IReadOnlyList<ProcessInfo> TopProcesses,
    IReadOnlyList<ServiceInfo> Services, IReadOnlyList<CheckInfo> Checks, IReadOnlyList<ContainerInfo>? Containers, string? DockerVersion,
    IReadOnlyList<int>? ListeningPorts = null);

public sealed record K8sNode(
    string Name, bool Ready, string? Roles, string? KubeletVersion, double CpuCapacityCores, long MemoryCapacityBytes,
    double? CpuUsageCores, long? MemoryUsageBytes, int PodCount, int PodCapacity, string? Pressure);
public sealed record K8sPod(
    string Namespace, string Name, string? Node, string Phase, int ReadyContainers, int TotalContainers, int Restarts,
    string? OwnerKind, string? OwnerName, double? CpuCores, long? MemoryBytes, string? Reason);
public sealed record K8sWorkload(string Namespace, string Kind, string Name, int Desired, int Ready);
public sealed record KubernetesSnapshot(IReadOnlyList<K8sNode> Nodes, IReadOnlyList<K8sPod> Pods, IReadOnlyList<K8sWorkload> Workloads);
