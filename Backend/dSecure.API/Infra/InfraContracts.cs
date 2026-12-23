using System.ComponentModel.DataAnnotations;
using dSecure.Domain;

namespace dSecure.API.Infra;

// ---------- ingestion (host agent -> API, X-API-Key) ----------

public sealed record HostInfoDto(
    [Required, MaxLength(200)] string Name, string? Platform, string? OsDescription, string? Architecture, int CpuCores, long MemoryTotalBytes,
    string? IpAddress, string? AgentVersion, int IntervalSeconds);

/// <summary>One report from a host. Numbers outside their range are clamped, lists are capped; an agent may leave out anything it does not collect.</summary>
public sealed record InfraReportRequest(
    [Required] HostInfoDto Host, DateTime? Timestamp,
    double CpuPercent, double? Load1, long MemoryUsedBytes, long SwapUsedBytes, long SwapTotalBytes, long UptimeSeconds,
    double NetRxBytesPerSec, double NetTxBytesPerSec, int ProcessCount,
    List<DiskInfo>? Disks, List<NicInfo>? Interfaces, List<ProcessInfo>? TopProcesses, List<ServiceInfo>? Services, List<CheckInfo>? Checks,
    List<ContainerInfo>? Containers, string? DockerVersion, List<int>? ListeningPorts = null);

public sealed record KubernetesReportRequest(
    [Required, MaxLength(200)] string ClusterName, string? Version, int IntervalSeconds,
    List<K8sNode>? Nodes, List<K8sPod>? Pods, List<K8sWorkload>? Workloads);

// ---------- reading (UI -> API, JWT) ----------

/// <param name="Status">up (reported within three intervals) or down.</param>
public sealed record InfraHostDto(
    Guid Id, Guid ApplicationId, string? ApplicationName, string Name, string Platform, string? OsDescription, string? Architecture, int CpuCores,
    long MemoryTotalBytes, string? IpAddress, string? AgentVersion, int IntervalSeconds, string Status, DateTime FirstSeenAt, DateTime LastSeenAt,
    long UptimeSeconds, double CpuPercent, double MemoryPercent, double SwapPercent, double DiskMaxPercent, double NetRxBytesPerSec,
    double NetTxBytesPerSec, double? Load1, int ProcessCount, int? ContainersRunning, int? ContainersTotal, int ServicesStopped, int ChecksFailing);

public sealed record InfraHostDetailDto(InfraHostDto Host, HostSnapshot? Snapshot);

public sealed record InfraPointDto(
    DateTime Time, double Cpu, double Memory, double Swap, double Disk, double NetRx, double NetTx, double? Load1, int Samples);

/// <param name="UptimePercent">Reports received ÷ reports expected over the window (clipped to when the host was first seen).</param>
public sealed record InfraSeriesDto(int BucketSeconds, double UptimePercent, IReadOnlyList<InfraPointDto> Points);

public sealed record HostRef(Guid Id, string Name, double Value, string? Detail);
public sealed record DiskAlertDto(Guid HostId, string HostName, string Mount, double UsedPercent, long FreeBytes);

public sealed record InfraOverviewDto(
    int Hosts, int HostsUp, int HostsDown, double? AvgCpu, double? AvgMemory, int DisksNearlyFull,
    int ContainersRunning, int ContainersTotal, int ServicesStopped, int ChecksFailing,
    int Clusters, int ClustersStale, int NodesNotReady, int PodsUnhealthy,
    IReadOnlyList<HostRef> TopCpu, IReadOnlyList<HostRef> TopMemory, IReadOnlyList<HostRef> DownHosts, IReadOnlyList<DiskAlertDto> FullestDisks,
    IReadOnlyList<PlatformCount> Platforms);

public sealed record PlatformCount(string Platform, int Count);

public sealed record InfraContainerDto(Guid HostId, string HostName, ContainerInfo Container);
public sealed record InfraServiceDto(Guid HostId, string HostName, string Name, string Status, string? Detail);
public sealed record InfraCheckDto(Guid HostId, string HostName, CheckInfo Check);
public sealed record InfraServicesDto(IReadOnlyList<InfraServiceDto> Services, IReadOnlyList<InfraCheckDto> Checks);

/// <param name="Status">up (reported recently) or stale.</param>
public sealed record KubernetesClusterDto(
    Guid Id, Guid ApplicationId, string Name, string? Version, string Status, DateTime FirstSeenAt, DateTime LastSeenAt,
    int NodeCount, int NodesReady, int PodCount, int PodsUnhealthy, int Workloads, int WorkloadsDegraded, int Namespaces);

public sealed record KubernetesClusterDetailDto(KubernetesClusterDto Cluster, KubernetesSnapshot? Snapshot);
