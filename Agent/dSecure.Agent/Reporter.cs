using System.Net.Http.Json;
using System.Text.Json;
using dSecure.Domain;

namespace dSecure.Agent;

/// <summary>The body of <c>POST /api/ingest/infra</c>. Property names must match the server's <c>InfraReportRequest</c> (a test posts this exact type).</summary>
public sealed record HostInfo(string Name, string Platform, string? OsDescription, string? Architecture, int CpuCores, long MemoryTotalBytes, string? IpAddress, string? AgentVersion, int IntervalSeconds);

public sealed record HostReport(
    HostInfo Host, DateTime Timestamp, double CpuPercent, double? Load1, long MemoryUsedBytes, long SwapUsedBytes, long SwapTotalBytes, long UptimeSeconds,
    double NetRxBytesPerSec, double NetTxBytesPerSec, int ProcessCount, IReadOnlyList<DiskInfo> Disks, IReadOnlyList<NicInfo> Interfaces,
    IReadOnlyList<ProcessInfo> TopProcesses, IReadOnlyList<ServiceInfo> Services, IReadOnlyList<CheckInfo> Checks, IReadOnlyList<ContainerInfo>? Containers, string? DockerVersion, IReadOnlyList<int>? ListeningPorts = null);

public sealed record ClusterReport(string ClusterName, string? Version, int IntervalSeconds, IReadOnlyList<K8sNode> Nodes, IReadOnlyList<K8sPod> Pods, IReadOnlyList<K8sWorkload> Workloads);

/// <summary>Sends reports to dSecure with the API key. A failed send is logged and the next interval simply tries again (no local queue).</summary>
public sealed class Reporter(IHttpClientFactory http, AgentOptions options, ILogger<Reporter> log)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private int _failures;

    public Task<bool> SendHostAsync(HostReport r, CancellationToken ct) => PostAsync("api/ingest/infra", r, ct);
    public Task<bool> SendClusterAsync(ClusterReport r, CancellationToken ct) => PostAsync("api/ingest/kubernetes", r, ct);

    private async Task<bool> PostAsync<T>(string path, T body, CancellationToken ct)
    {
        try
        {
            using var res = await http.CreateClient("dsecure").PostAsJsonAsync(path, body, Json, ct);
            if (res.IsSuccessStatusCode) { if (_failures > 0) log.LogInformation("Reporting to dSecure works again."); _failures = 0; return true; }
            var detail = res.StatusCode == System.Net.HttpStatusCode.Unauthorized ? "the API key was rejected (revoked, wrong, or its organization is suspended)" : $"HTTP {(int)res.StatusCode}";
            Fail(detail);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            Fail(ex.Message);
        }
        return false;
    }

    // Log the first failure and then every tenth, so an outage does not fill the disk.
    private void Fail(string reason)
    {
        if (_failures++ % 10 == 0) log.LogWarning("Could not send a report to {Server}: {Reason}", options.ServerUrl, reason);
    }
}
