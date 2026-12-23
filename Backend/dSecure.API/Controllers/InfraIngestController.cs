using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Contracts;
using dSecure.API.Infra;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;
using Npgsql;

namespace dSecure.API.Controllers;

/// <summary>
/// Reports from the dSecure host agent. Authenticated with an application API key, like all ingestion: organization and
/// application come from the key, never from the payload. The agent is trusted no more than a browser, so every number is
/// clamped and every list capped before it is stored.
/// </summary>
[ApiController]
[Route("api/ingest")]
[Authorize(AuthenticationSchemes = ApiKeys.Scheme)]
[EnableRateLimiting("ingest")]
public sealed class InfraIngestController(AppDbContext db, ILogger<InfraIngestController> log, SecurityMonitoring.SecurityDetector detector) : ControllerBase
{
    private const int MaxFutureSkewMinutes = 10;
    private const int MaxDisks = 64, MaxInterfaces = 32, MaxProcesses = 50, MaxServices = 300, MaxChecks = 100, MaxContainers = 500;
    private const int MaxNodes = 500, MaxPods = 6000, MaxWorkloads = 3000;

    [HttpPost("infra")]
    [RequestSizeLimit(2_000_000)]
    public async Task<IActionResult> Report(InfraReportRequest req, CancellationToken ct)
    {
        var name = Line(req.Host.Name, 200);
        if (string.IsNullOrWhiteSpace(name)) return BadRequest(new ProblemDetails { Status = 400, Title = "host.name is required." });

        var orgId = User.OrgId();
        var appId = User.AppId();
        var now = DateTime.UtcNow;
        var ts = req.Timestamp is { } t ? t.ToUtc() : now;
        if (ts > now.AddMinutes(MaxFutureSkewMinutes)) ts = now; // wrong clock on the agent

        var disks = (req.Disks ?? []).Take(MaxDisks)
            .Where(d => !string.IsNullOrWhiteSpace(d.Mount) && d.TotalBytes > 0)
            .Select(d => new DiskInfo(Line(d.Mount, 200)!, Line(d.FileSystem, 30), Math.Max(0, d.TotalBytes), Math.Clamp(d.UsedBytes, 0, d.TotalBytes))).ToList();
        var snapshot = new HostSnapshot(
            disks,
            (req.Interfaces ?? []).Take(MaxInterfaces).Select(n => new NicInfo(Line(n.Name, 100) ?? "?", Rate(n.RxBytesPerSec), Rate(n.TxBytesPerSec), Math.Max(0, n.Errors))).ToList(),
            (req.TopProcesses ?? []).Take(MaxProcesses).Select(p => new ProcessInfo(p.Pid, Line(p.Name, 200) ?? "?", Pct(p.CpuPercent, 100 * 256), Math.Max(0, p.MemoryBytes), Line(p.User, 100))).ToList(),
            (req.Services ?? []).Take(MaxServices).Where(s => !string.IsNullOrWhiteSpace(s.Name))
                .Select(s => new ServiceInfo(Line(s.Name, 200)!, NormalizeServiceStatus(s.Status), Line(s.Detail, 300))).ToList(),
            (req.Checks ?? []).Take(MaxChecks).Where(c => !string.IsNullOrWhiteSpace(c.Name))
                .Select(c => new CheckInfo(Line(c.Name, 100)!, Line(c.Kind, 10)?.ToLowerInvariant() == "http" ? "http" : "tcp", Line(c.Target, 300) ?? "", c.Up,
                    c.LatencyMs is { } l && double.IsFinite(l) ? Math.Max(0, l) : null, Line(c.Error, 300))).ToList(),
            req.Containers?.Take(MaxContainers).Select(c => new ContainerInfo(
                Line(c.Id, 64) ?? "", Line(c.Name, 200) ?? "?", Line(c.Image, 300) ?? "", Line(c.State, 20)?.ToLowerInvariant() ?? "unknown", Line(c.Status, 100),
                Pct(c.CpuPercent, 100 * 256), Math.Max(0, c.MemoryBytes), Math.Max(0, c.MemoryLimitBytes), Rate(c.NetRxBytesPerSec), Rate(c.NetTxBytesPerSec), Math.Max(0, c.RestartCount))).ToList(),
            Line(req.DockerVersion, 40),
            req.ListeningPorts?.Where(p => p is > 0 and <= 65535).Distinct().Take(500).ToList());

        var memTotal = Math.Max(0, req.Host.MemoryTotalBytes);
        var memPct = memTotal == 0 ? 0 : Pct(100.0 * req.MemoryUsedBytes / memTotal, 100);
        var swapPct = req.SwapTotalBytes <= 0 ? 0 : Pct(100.0 * req.SwapUsedBytes / req.SwapTotalBytes, 100);
        var diskMax = disks.Count == 0 ? 0 : disks.Max(d => 100.0 * d.UsedBytes / d.TotalBytes);
        var cpu = Pct(req.CpuPercent, 100);
        var load = req.Load1 is { } l1 && double.IsFinite(l1) ? Math.Max(0, l1) : (double?)null;

        var (host, refused) = await FindOrCreateAsync(orgId, appId, name, now, ct);
        if (host is null) return Conflict(new ProblemDetails { Status = 409, Title = refused });
        var interval = Math.Clamp(req.Host.IntervalSeconds <= 0 ? 30 : req.Host.IntervalSeconds, 5, 3600);

        db.InfraSamples.Add(new InfraSample
        {
            HostId = host.Id, OrganizationId = orgId, Timestamp = ts, CpuPercent = cpu, MemoryPercent = memPct, SwapPercent = swapPct,
            DiskMaxPercent = diskMax, NetRxBytesPerSec = Rate(req.NetRxBytesPerSec), NetTxBytesPerSec = Rate(req.NetTxBytesPerSec), Load1 = load,
            ProcessCount = Math.Max(0, req.ProcessCount),
        });

        // An older report (agent resending after an outage) adds history but must not overwrite the newer latest reading.
        if (ts >= host.LastSeenAt || host.SnapshotJson is null)
        {
            host.LastSeenAt = ts;
            host.Platform = req.Host.Platform?.ToLowerInvariant() switch { "windows" => "Windows", "linux" => "Linux", _ => "Other" };
            host.OsDescription = Line(req.Host.OsDescription, 300);
            host.Architecture = Line(req.Host.Architecture, 30);
            host.CpuCores = Math.Clamp(req.Host.CpuCores, 0, 4096);
            host.MemoryTotalBytes = memTotal;
            host.IpAddress = Line(req.Host.IpAddress, 64);
            host.AgentVersion = Line(req.Host.AgentVersion, 40);
            host.IntervalSeconds = interval;
            host.CpuPercent = cpu;
            host.MemoryPercent = memPct;
            host.SwapPercent = swapPct;
            host.DiskMaxPercent = diskMax;
            host.NetRxBytesPerSec = Rate(req.NetRxBytesPerSec);
            host.NetTxBytesPerSec = Rate(req.NetTxBytesPerSec);
            host.Load1 = load;
            host.UptimeSeconds = Math.Max(0, req.UptimeSeconds);
            host.ProcessCount = Math.Max(0, req.ProcessCount);
            host.SnapshotJson = JsonSerializer.Serialize(snapshot, InfraRules.Json);
        }

        // Old agents send no port list: that is "unknown", not "nothing open".
        if (snapshot.ListeningPorts is { } ports && ts >= host.LastSeenAt)
            await Vulnerabilities.FindingSync.ApplyAsync(db, orgId, FindingSource.Host, host.Id, host.Name, Vulnerabilities.ConfigurationChecks.Host(ports), ct);

        await db.SaveChangesAsync(ct);
        await db.Applications.Where(a => a.Id == appId && a.OrganizationId == orgId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastTelemetryAt, now), ct);
        await detector.InspectHostAsync(orgId, appId, name, snapshot.TopProcesses, ct);
        log.LogDebug("Infra report from {Host} for application {ApplicationId}", name, appId);
        return Accepted();
    }

    [HttpPost("kubernetes")]
    [RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> ReportKubernetes(KubernetesReportRequest req, CancellationToken ct)
    {
        var name = Line(req.ClusterName, 200);
        if (string.IsNullOrWhiteSpace(name)) return BadRequest(new ProblemDetails { Status = 400, Title = "clusterName is required." });
        var orgId = User.OrgId();
        var appId = User.AppId();
        var now = DateTime.UtcNow;

        var nodes = (req.Nodes ?? []).Take(MaxNodes).Select(n => new K8sNode(Line(n.Name, 253) ?? "?", n.Ready, Line(n.Roles, 100), Line(n.KubeletVersion, 50),
            Math.Max(0, n.CpuCapacityCores), Math.Max(0, n.MemoryCapacityBytes), n.CpuUsageCores is { } c && double.IsFinite(c) ? Math.Max(0, c) : null,
            n.MemoryUsageBytes is { } m ? Math.Max(0, m) : null, Math.Max(0, n.PodCount), Math.Max(0, n.PodCapacity), Line(n.Pressure, 100))).ToList();
        var pods = (req.Pods ?? []).Take(MaxPods).Select(p => new K8sPod(Line(p.Namespace, 253) ?? "", Line(p.Name, 253) ?? "?", Line(p.Node, 253), Line(p.Phase, 20) ?? "Unknown",
            Math.Max(0, p.ReadyContainers), Math.Max(0, p.TotalContainers), Math.Max(0, p.Restarts), Line(p.OwnerKind, 50), Line(p.OwnerName, 253),
            p.CpuCores is { } c && double.IsFinite(c) ? Math.Max(0, c) : null, p.MemoryBytes is { } m ? Math.Max(0, m) : null, Line(p.Reason, 200))).ToList();
        var workloads = (req.Workloads ?? []).Take(MaxWorkloads).Select(w => new K8sWorkload(Line(w.Namespace, 253) ?? "", Line(w.Kind, 30) ?? "", Line(w.Name, 253) ?? "?",
            Math.Max(0, w.Desired), Math.Max(0, w.Ready))).ToList();

        var cluster = await db.KubernetesClusters.FirstOrDefaultAsync(c => c.OrganizationId == orgId && c.ApplicationId == appId && c.Name == name, ct);
        if (cluster is null)
        {
            cluster = new KubernetesCluster { OrganizationId = orgId, ApplicationId = appId, Name = name, FirstSeenAt = now };
            db.KubernetesClusters.Add(cluster);
        }
        cluster.Version = Line(req.Version, 60);
        cluster.IntervalSeconds = Math.Clamp(req.IntervalSeconds <= 0 ? 60 : req.IntervalSeconds, 5, 3600);
        cluster.LastSeenAt = now;
        cluster.NodeCount = nodes.Count;
        cluster.NodesReady = nodes.Count(n => n.Ready);
        cluster.PodCount = pods.Count;
        cluster.PodsUnhealthy = pods.Count(p => !InfraRules.PodHealthy(p));
        cluster.SnapshotJson = JsonSerializer.Serialize(new KubernetesSnapshot(nodes, pods, workloads), InfraRules.Json);

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict(new ProblemDetails { Status = 409, Title = "Two reports for the same cluster arrived at once; the next one will succeed." });
        }
        await db.Applications.Where(a => a.Id == appId && a.OrganizationId == orgId).ExecuteUpdateAsync(s => s.SetProperty(a => a.LastTelemetryAt, now), ct);
        return Accepted();
    }

    /// <summary>First report creates the host. Two first reports racing hit the unique index; the loser re-reads the winner's row.</summary>
    private async Task<(InfraHost? Host, string? Refused)> FindOrCreateAsync(Guid orgId, Guid appId, string name, DateTime now, CancellationToken ct)
    {
        var host = await db.InfraHosts.FirstOrDefaultAsync(h => h.OrganizationId == orgId && h.ApplicationId == appId && h.Name == name, ct);
        if (host is not null) return (host, null);

        if (await Admin.OrgLimits.HostLimitAsync(db, orgId, ct) is { } limit) return (null, limit);

        host = new InfraHost { OrganizationId = orgId, ApplicationId = appId, Name = name, FirstSeenAt = now, LastSeenAt = DateTime.UnixEpoch };
        db.InfraHosts.Add(host);
        try { await db.SaveChangesAsync(ct); return (host, null); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.Entry(host).State = EntityState.Detached;
            return (await db.InfraHosts.FirstAsync(h => h.OrganizationId == orgId && h.ApplicationId == appId && h.Name == name, ct), null);
        }
    }

    private static string? Line(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim().ReplaceLineEndings(" ");
        return t.Length <= max ? t : t[..max];
    }

    private static double Pct(double v, double max) => double.IsFinite(v) ? Math.Clamp(v, 0, max) : 0;
    private static double Rate(double v) => double.IsFinite(v) ? Math.Max(0, v) : 0;
    private static string NormalizeServiceStatus(string? s) => s?.Trim().ToLowerInvariant() switch { "running" or "active" => "Running", "stopped" or "inactive" or "failed" => "Stopped", _ => "Unknown" };
}
