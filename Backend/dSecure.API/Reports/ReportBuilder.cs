using System.Globalization;
using Microsoft.EntityFrameworkCore;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Reports;

public sealed record ReportSection(string Title, List<string> Columns, List<List<string>> Rows);
public sealed record Report(ReportType Type, string Title, DateTime From, DateTime To, List<ReportSection> Sections);

/// <summary>Builds every report as plain tables, so the screen, CSV, print/PDF and email all show the same thing.</summary>
public sealed class ReportBuilder(AppDbContext db, IApmStore apm)
{
    private const int TopRows = 25;

    public async Task<Report> BuildAsync(Guid organizationId, ReportType type, DateTime from, DateTime to, CancellationToken ct)
    {
        var sections = type switch
        {
            ReportType.Performance => await PerformanceAsync(organizationId, from, to, ct),
            ReportType.Infrastructure => await InfrastructureAsync(organizationId, from, to, ct),
            ReportType.Security => await SecurityAsync(organizationId, from, to, ct),
            ReportType.Incidents => await IncidentsAsync(organizationId, from, to, ct),
            ReportType.Usage => await UsageAsync(organizationId, from, to, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown report."),
        };
        return new(type, $"{type} report", from, to, sections);
    }

    private async Task<List<ReportSection>> PerformanceAsync(Guid org, DateTime from, DateTime to, CancellationToken ct)
    {
        var q = new ApmQuery { OrganizationId = org, From = from, To = to, Limit = TopRows };
        var services = await apm.ServicesAsync(q, ct);
        var endpoints = await apm.EndpointsAsync(q, ApmSort.TotalTime, ct);
        var errors = await apm.ErrorsAsync(q, false, ct);
        return
        [
            new("Services", ["Service", "Requests", "Errors", "Average ms", "p95 ms"],
                services.Select(s => Row(s.Service, s.Requests, s.Errors, s.AvgMs, s.P95Ms)).ToList()),
            new("Busiest endpoints", ["Service", "Endpoint", "Calls", "Errors", "p95 ms"],
                endpoints.Select(e => Row(e.Service, e.Name, e.Calls, e.Errors, e.P95Ms)).ToList()),
            new("Most frequent errors", ["Service", "Error", "Occurrences", "Last seen (UTC)"],
                errors.Select(e => Row(e.Service, e.Message, e.Occurrences, e.LastSeen)).ToList()),
        ];
    }

    private async Task<List<ReportSection>> InfrastructureAsync(Guid org, DateTime from, DateTime to, CancellationToken ct)
    {
        var hosts = await db.InfraHosts.AsNoTracking().Where(h => h.OrganizationId == org).OrderBy(h => h.Name).Select(h => new { h.Id, h.Name, h.Platform, h.LastSeenAt }).ToListAsync(ct);
        var stats = await db.InfraSamples.Where(s => s.OrganizationId == org && s.Timestamp >= from && s.Timestamp <= to).GroupBy(s => s.HostId)
            .Select(g => new { g.Key, Cpu = g.Average(x => x.CpuPercent), CpuMax = g.Max(x => x.CpuPercent), Mem = g.Average(x => x.MemoryPercent), Disk = g.Max(x => x.DiskMaxPercent) })
            .ToDictionaryAsync(x => x.Key, ct);
        return
        [
            new("Servers", ["Server", "Platform", "Average CPU %", "Peak CPU %", "Average memory %", "Fullest disk %", "Last report (UTC)"],
                hosts.Select(h => stats.TryGetValue(h.Id, out var s)
                    ? Row(h.Name, h.Platform, s.Cpu, s.CpuMax, s.Mem, s.Disk, h.LastSeenAt)
                    : Row(h.Name, h.Platform, "no data", "", "", "", h.LastSeenAt)).ToList()),
        ];
    }

    private async Task<List<ReportSection>> SecurityAsync(Guid org, DateTime from, DateTime to, CancellationToken ct)
    {
        var events = db.SecurityEvents.AsNoTracking().Where(e => e.OrganizationId == org && e.LastSeen >= from && e.LastSeen <= to);
        var byType = await events.GroupBy(e => new { e.Category, e.Severity }).Select(g => new { g.Key.Category, g.Key.Severity, Events = g.Count(), Hits = g.Sum(x => x.Count) }).ToListAsync(ct);
        var latest = await events.OrderByDescending(e => e.LastSeen).Take(TopRows).ToListAsync(ct);
        var findings = await db.VulnerabilityFindings.AsNoTracking().Where(f => f.OrganizationId == org && f.Status == FindingStatus.Open).ToListAsync(ct);
        return
        [
            new("Security events by type", ["Category", "Severity", "Events", "Occurrences"],
                byType.OrderByDescending(x => x.Severity).Select(x => Row(x.Category, x.Severity, x.Events, x.Hits)).ToList()),
            new("Latest security events", ["When (UTC)", "Severity", "What", "Source address"],
                latest.Select(e => Row(e.LastSeen, e.Severity, e.Title, e.SourceIp ?? "")).ToList()),
            new("Open vulnerabilities", ["Severity", "Where", "Finding", "What to do"],
                findings.OrderByDescending(f => f.Severity).Take(100).Select(f => Row(f.Severity, f.SourceName, f.Title, f.Remediation)).ToList()),
        ];
    }

    private async Task<List<ReportSection>> IncidentsAsync(Guid org, DateTime from, DateTime to, CancellationToken ct)
    {
        var list = await db.Incidents.AsNoTracking().Where(i => i.OrganizationId == org && i.StartedAt >= from && i.StartedAt <= to).OrderByDescending(i => i.StartedAt).ToListAsync(ct);
        var toAck = list.Where(i => i.AcknowledgedAt != null).Select(i => (i.AcknowledgedAt!.Value - i.StartedAt).TotalMinutes).ToList();
        var toResolve = list.Where(i => i.ResolvedAt != null).Select(i => (i.ResolvedAt!.Value - i.StartedAt).TotalMinutes).ToList();
        return
        [
            new("Summary", ["Incidents", "Still open", "Average minutes to acknowledge", "Average minutes to resolve"],
                [Row(list.Count, list.Count(i => i.ResolvedAt == null), toAck.Count == 0 ? "" : toAck.Average(), toResolve.Count == 0 ? "" : toResolve.Average())]),
            new("Incidents", ["Started (UTC)", "Severity", "Status", "Title", "Resolved (UTC)"],
                list.Take(200).Select(i => Row(i.StartedAt, i.Severity, i.Status, i.Title, i.ResolvedAt is { } r ? r : "")).ToList()),
        ];
    }

    private async Task<List<ReportSection>> UsageAsync(Guid org, DateTime from, DateTime to, CancellationToken ct)
    {
        var logs = await db.Logs.LongCountAsync(x => x.OrganizationId == org && x.Timestamp >= from && x.Timestamp <= to, ct);
        var spans = await db.Spans.LongCountAsync(x => x.OrganizationId == org && x.StartTime >= from && x.StartTime <= to, ct);
        var metrics = await db.MetricPoints.LongCountAsync(x => x.OrganizationId == org && x.Timestamp >= from && x.Timestamp <= to, ct);
        var samples = await db.InfraSamples.LongCountAsync(x => x.OrganizationId == org && x.Timestamp >= from && x.Timestamp <= to, ct);
        return
        [
            new("Received in this period", ["Data", "Records"],
                [Row("Log entries", logs), Row("Trace spans", spans), Row("Metric points", metrics), Row("Server reports", samples)]),
            new("In the organization now", ["Item", "Count"],
            [
                Row("Members", await db.OrganizationMembers.CountAsync(x => x.OrganizationId == org, ct)),
                Row("Applications", await db.Applications.CountAsync(x => x.OrganizationId == org && !x.IsArchived, ct)),
                Row("Servers", await db.InfraHosts.CountAsync(x => x.OrganizationId == org, ct)),
                Row("Uptime monitors", await db.Monitors.CountAsync(x => x.OrganizationId == org, ct)),
            ]),
        ];
    }

    private static List<string> Row(params object[] cells) => cells.Select(c => c switch
    {
        DateTime d => d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        double d => d.ToString("0.#", CultureInfo.InvariantCulture),
        _ => Convert.ToString(c, CultureInfo.InvariantCulture) ?? "",
    }).ToList();
}
