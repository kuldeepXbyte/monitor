using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Accounts;
using dSecure.API.Infra;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

/// <summary>Infrastructure monitoring (hosts, containers, services, Kubernetes) as seen by users. Everything is scoped to the caller's organization.</summary>
[ApiController]
[Route("api/infra")]
[Authorize]
public sealed class InfraController(AppDbContext db, IAuditLog audit) : ControllerBase
{
    private const int MaxLimit = 500;

    // ------------------------------------------------------------------ hosts
    [HttpGet("hosts")]
    public async Task<IReadOnlyList<InfraHostDto>> Hosts(
        [FromQuery] Guid? applicationId, [FromQuery] string? search, [FromQuery] string? status, [FromQuery] string? platform,
        [FromQuery] string sort = "name", [FromQuery] int limit = 200, CancellationToken ct = default)
    {
        var q = ScopedHosts(applicationId);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            q = q.Where(h => h.Name.ToLower().Contains(term) || (h.IpAddress != null && h.IpAddress.Contains(term)));
        }
        if (!string.IsNullOrWhiteSpace(platform)) { var p = platform.Trim(); q = q.Where(h => h.Platform == p); }

        var hosts = await q.OrderBy(h => h.Name).Take(Math.Clamp(limit, 1, MaxLimit)).ToListAsync(ct);
        var now = DateTime.UtcNow;
        var names = await AppNamesAsync(hosts.Select(h => h.ApplicationId), ct);
        var rows = hosts.Select(h => ToDto(h, names, now));
        if (!string.IsNullOrWhiteSpace(status)) rows = rows.Where(r => r.Status == status.Trim().ToLowerInvariant());
        rows = sort.ToLowerInvariant() switch
        {
            "cpu" => rows.OrderByDescending(r => r.CpuPercent),
            "memory" => rows.OrderByDescending(r => r.MemoryPercent),
            "disk" => rows.OrderByDescending(r => r.DiskMaxPercent),
            "lastseen" => rows.OrderByDescending(r => r.LastSeenAt),
            "status" => rows.OrderBy(r => r.Status == InfraRules.Down ? 0 : 1).ThenBy(r => r.Name),
            _ => rows.OrderBy(r => r.Name),
        };
        return rows.ToList();
    }

    [HttpGet("hosts/{id:guid}")]
    public async Task<ActionResult<InfraHostDetailDto>> Host(Guid id, CancellationToken ct)
    {
        var h = await db.InfraHosts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == User.OrgId(), ct);
        if (h is null) return NotFound();
        var names = await AppNamesAsync([h.ApplicationId], ct);
        return new InfraHostDetailDto(ToDto(h, names, DateTime.UtcNow), InfraRules.Read<HostSnapshot>(h.SnapshotJson));
    }

    /// <summary>Time series of one host plus its uptime over the same window. Buckets default to about 240 points.</summary>
    [HttpGet("hosts/{id:guid}/series")]
    public async Task<ActionResult<InfraSeriesDto>> Series(Guid id, [FromQuery] DateTime? from, [FromQuery] DateTime? to, [FromQuery] int? bucketSeconds, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var host = await db.InfraHosts.AsNoTracking().FirstOrDefaultAsync(h => h.Id == id && h.OrganizationId == orgId, ct);
        if (host is null) return NotFound();

        var end = (to ?? DateTime.UtcNow).ToUtc();
        var start = (from ?? end.AddHours(-1)).ToUtc();
        if (start >= end) return BadRequest(new ProblemDetails { Status = 400, Title = "'from' must be before 'to'." });
        if (end - start > TimeSpan.FromDays(31)) return BadRequest(new ProblemDetails { Status = 400, Title = "Time range is limited to 31 days." });

        var bucket = Math.Max(bucketSeconds ?? (int)Math.Ceiling((end - start).TotalSeconds / 240 / 5) * 5, Math.Max(5, host.IntervalSeconds));
        var samples = db.InfraSamples.AsNoTracking().Where(s => s.HostId == id && s.OrganizationId == orgId && s.Timestamp >= start && s.Timestamp <= end);
        var rows = await samples
            .GroupBy(s => (long)Math.Floor((s.Timestamp - start).TotalSeconds / bucket))
            .Select(g => new
            {
                Slot = g.Key, Cpu = g.Average(s => s.CpuPercent), Mem = g.Average(s => s.MemoryPercent), Swap = g.Average(s => s.SwapPercent),
                Disk = g.Max(s => s.DiskMaxPercent), Rx = g.Average(s => s.NetRxBytesPerSec), Tx = g.Average(s => s.NetTxBytesPerSec),
                Load = g.Average(s => s.Load1), N = g.Count(),
            })
            .OrderBy(r => r.Slot).ToListAsync(ct);

        // Uptime = reports received / reports expected, over the part of the window in which the host existed.
        var effectiveStart = start > host.FirstSeenAt ? start : host.FirstSeenAt;
        var windowEnd = end < DateTime.UtcNow ? end : DateTime.UtcNow;
        var expected = Math.Max(1.0, (windowEnd - effectiveStart).TotalSeconds / Math.Max(5, host.IntervalSeconds));
        var received = rows.Sum(r => r.N);
        var uptime = Math.Round(Math.Min(100.0, 100.0 * received / expected), 2);

        return new InfraSeriesDto(bucket, uptime, rows.Select(r => new InfraPointDto(
            DateTime.SpecifyKind(start.AddSeconds(r.Slot * bucket), DateTimeKind.Utc), r.Cpu, r.Mem, r.Swap, r.Disk, r.Rx, r.Tx, r.Load, r.N)).ToList());
    }

    /// <summary>Removes a host and its history (a decommissioned server). A live agent would simply register it again.</summary>
    [HttpDelete("hosts/{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> DeleteHost(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var host = await db.InfraHosts.FirstOrDefaultAsync(h => h.Id == id && h.OrganizationId == orgId, ct);
        if (host is null) return NotFound();
        await db.InfraSamples.Where(s => s.HostId == id && s.OrganizationId == orgId).ExecuteDeleteAsync(ct);
        await db.VulnerabilityFindings.Where(f => f.OrganizationId == orgId && f.SourceId == id).ExecuteDeleteAsync(ct);
        db.InfraHosts.Remove(host);
        audit.Record(orgId, AuditActions.HostRemoved, "host", id.ToString(), host.Name);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ------------------------------------------------------------------ across hosts
    [HttpGet("overview")]
    public async Task<InfraOverviewDto> Overview([FromQuery] Guid? applicationId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var hosts = await ScopedHosts(applicationId).ToListAsync(ct);
        var up = hosts.Where(h => InfraRules.HostStatus(h, now) == InfraRules.Up).ToList();
        var down = hosts.Except(up).ToList();
        var snaps = hosts.Select(h => (Host: h, Snap: InfraRules.Read<HostSnapshot>(h.SnapshotJson))).ToList();
        // Detail of a host that is down is old news; counts of stopped services / failing checks come from hosts that report.
        var live = snaps.Where(x => up.Contains(x.Host)).ToList();

        var containers = snaps.Where(x => x.Snap?.Containers is not null).SelectMany(x => x.Snap!.Containers!).ToList();
        var fullDisks = snaps.Where(x => x.Snap is not null)
            .SelectMany(x => x.Snap!.Disks.Select(d => new DiskAlertDto(x.Host.Id, x.Host.Name, d.Mount, Math.Round(100.0 * d.UsedBytes / d.TotalBytes, 1), d.TotalBytes - d.UsedBytes)))
            .OrderByDescending(d => d.UsedPercent).ToList();

        var clusters = await ScopedClusters(applicationId).ToListAsync(ct);
        var liveClusters = clusters.Where(c => InfraRules.ClusterStatus(c, now) == InfraRules.Up).ToList();

        HostRef Ref(InfraHost h, double v, string? d = null) => new(h.Id, h.Name, Math.Round(v, 1), d);
        return new InfraOverviewDto(
            hosts.Count, up.Count, down.Count,
            up.Count == 0 ? null : Math.Round(up.Average(h => h.CpuPercent), 1), up.Count == 0 ? null : Math.Round(up.Average(h => h.MemoryPercent), 1),
            fullDisks.Count(d => d.UsedPercent >= InfraRules.DiskNearlyFullPercent),
            containers.Count(c => c.State == "running"), containers.Count,
            live.Sum(x => x.Snap?.Services.Count(s => s.Status == "Stopped") ?? 0), live.Sum(x => x.Snap?.Checks.Count(c => !c.Up) ?? 0),
            clusters.Count, clusters.Count - liveClusters.Count, liveClusters.Sum(c => c.NodeCount - c.NodesReady), liveClusters.Sum(c => c.PodsUnhealthy),
            up.OrderByDescending(h => h.CpuPercent).Take(5).Select(h => Ref(h, h.CpuPercent)).ToList(),
            up.OrderByDescending(h => h.MemoryPercent).Take(5).Select(h => Ref(h, h.MemoryPercent)).ToList(),
            down.OrderBy(h => h.LastSeenAt).Take(10).Select(h => Ref(h, (now - h.LastSeenAt).TotalSeconds, h.LastSeenAt.ToString("o"))).ToList(),
            fullDisks.Take(8).ToList(),
            hosts.GroupBy(h => h.Platform).Select(g => new PlatformCount(g.Key, g.Count())).OrderByDescending(p => p.Count).ToList());
    }

    [HttpGet("containers")]
    public async Task<IReadOnlyList<InfraContainerDto>> Containers([FromQuery] Guid? applicationId, [FromQuery] string? state, [FromQuery] string? search, CancellationToken ct)
    {
        var hosts = await ScopedHosts(applicationId).ToListAsync(ct);
        var rows = hosts.SelectMany(h => (InfraRules.Read<HostSnapshot>(h.SnapshotJson)?.Containers ?? []).Select(c => new InfraContainerDto(h.Id, h.Name, c)));
        if (!string.IsNullOrWhiteSpace(state)) rows = rows.Where(r => r.Container.State == state.Trim().ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(search))
        {
            var t = search.Trim();
            rows = rows.Where(r => r.Container.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || r.Container.Image.Contains(t, StringComparison.OrdinalIgnoreCase) || r.HostName.Contains(t, StringComparison.OrdinalIgnoreCase));
        }
        return rows.OrderBy(r => r.Container.State == "running" ? 1 : 0).ThenByDescending(r => r.Container.CpuPercent).Take(2000).ToList();
    }

    /// <summary>Service states and availability checks (TCP/HTTP probes) reported by every host agent.</summary>
    [HttpGet("services")]
    public async Task<InfraServicesDto> Services([FromQuery] Guid? applicationId, CancellationToken ct)
    {
        var hosts = await ScopedHosts(applicationId).ToListAsync(ct);
        var snaps = hosts.Select(h => (Host: h, Snap: InfraRules.Read<HostSnapshot>(h.SnapshotJson))).Where(x => x.Snap is not null).ToList();
        var services = snaps.SelectMany(x => x.Snap!.Services.Select(s => new InfraServiceDto(x.Host.Id, x.Host.Name, s.Name, s.Status, s.Detail)))
            .OrderBy(s => s.Status == "Stopped" ? 0 : s.Status == "Unknown" ? 1 : 2).ThenBy(s => s.HostName).ThenBy(s => s.Name).ToList();
        var checks = snaps.SelectMany(x => x.Snap!.Checks.Select(c => new InfraCheckDto(x.Host.Id, x.Host.Name, c)))
            .OrderBy(c => c.Check.Up ? 1 : 0).ThenBy(c => c.HostName).ThenBy(c => c.Check.Name).ToList();
        return new InfraServicesDto(services, checks);
    }

    // ------------------------------------------------------------------ kubernetes
    [HttpGet("kubernetes/clusters")]
    public async Task<IReadOnlyList<KubernetesClusterDto>> Clusters([FromQuery] Guid? applicationId, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var rows = await ScopedClusters(applicationId).OrderBy(c => c.Name).ToListAsync(ct);
        return rows.Select(c => ToDto(c, now)).ToList();
    }

    [HttpGet("kubernetes/clusters/{id:guid}")]
    public async Task<ActionResult<KubernetesClusterDetailDto>> Cluster(Guid id, CancellationToken ct)
    {
        var c = await db.KubernetesClusters.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == User.OrgId(), ct);
        if (c is null) return NotFound();
        return new KubernetesClusterDetailDto(ToDto(c, DateTime.UtcNow), InfraRules.Read<KubernetesSnapshot>(c.SnapshotJson));
    }

    [HttpDelete("kubernetes/clusters/{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> DeleteCluster(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var c = await db.KubernetesClusters.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == orgId, ct);
        if (c is null) return NotFound();
        db.KubernetesClusters.Remove(c);
        audit.Record(orgId, AuditActions.ClusterRemoved, "cluster", id.ToString(), c.Name);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    // ------------------------------------------------------------------ helpers
    private IQueryable<InfraHost> ScopedHosts(Guid? applicationId)
    {
        var orgId = User.OrgId();
        var q = db.InfraHosts.AsNoTracking().Where(h => h.OrganizationId == orgId);
        return applicationId is { } a ? q.Where(h => h.ApplicationId == a) : q;
    }

    private IQueryable<KubernetesCluster> ScopedClusters(Guid? applicationId)
    {
        var orgId = User.OrgId();
        var q = db.KubernetesClusters.AsNoTracking().Where(c => c.OrganizationId == orgId);
        return applicationId is { } a ? q.Where(c => c.ApplicationId == a) : q;
    }

    private async Task<Dictionary<Guid, string>> AppNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToList();
        return await db.Applications.AsNoTracking().Where(a => a.OrganizationId == User.OrgId() && distinct.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
    }

    private static InfraHostDto ToDto(InfraHost h, Dictionary<Guid, string> apps, DateTime now)
    {
        var snap = InfraRules.Read<HostSnapshot>(h.SnapshotJson);
        var status = InfraRules.HostStatus(h, now);
        return new InfraHostDto(
            h.Id, h.ApplicationId, apps.GetValueOrDefault(h.ApplicationId), h.Name, h.Platform, h.OsDescription, h.Architecture, h.CpuCores, h.MemoryTotalBytes,
            h.IpAddress, h.AgentVersion, h.IntervalSeconds, status, h.FirstSeenAt.AsUtc(), h.LastSeenAt.AsUtc(), h.UptimeSeconds, h.CpuPercent, h.MemoryPercent,
            h.SwapPercent, h.DiskMaxPercent, h.NetRxBytesPerSec, h.NetTxBytesPerSec, h.Load1, h.ProcessCount,
            snap?.Containers?.Count(c => c.State == "running"), snap?.Containers?.Count,
            snap?.Services.Count(s => s.Status == "Stopped") ?? 0, snap?.Checks.Count(c => !c.Up) ?? 0);
    }

    private static KubernetesClusterDto ToDto(KubernetesCluster c, DateTime now)
    {
        var snap = InfraRules.Read<KubernetesSnapshot>(c.SnapshotJson);
        return new KubernetesClusterDto(
            c.Id, c.ApplicationId, c.Name, c.Version, InfraRules.ClusterStatus(c, now), c.FirstSeenAt.AsUtc(), c.LastSeenAt.AsUtc(), c.NodeCount, c.NodesReady,
            c.PodCount, c.PodsUnhealthy, snap?.Workloads.Count ?? 0, snap?.Workloads.Count(w => w.Ready < w.Desired) ?? 0, snap?.Pods.Select(p => p.Namespace).Distinct().Count() ?? 0);
    }
}

internal static class InfraTime
{
    public static DateTime AsUtc(this DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
}
