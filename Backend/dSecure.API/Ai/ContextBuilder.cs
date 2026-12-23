using System.Text;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Reports;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Ai;

/// <summary>Collects the evidence for one question. Every query is limited to the caller's organization.</summary>
public sealed class ContextBuilder(AppDbContext db, ReportBuilder reports, ILogStore logs)
{
    private const int MaxChars = 60_000;

    /// <returns>Null when a referenced item does not exist in this organization.</returns>
    public async Task<string?> BuildAsync(Guid org, int hours, Guid? incidentId, long? securityEventId, string? traceId, CancellationToken ct)
    {
        var to = DateTime.UtcNow;
        var from = to.AddHours(-hours);
        var sb = new StringBuilder($"Time now (UTC): {to:u}. Data below covers the last {hours} hours unless stated.\n");

        // The item being asked about goes first, so truncation can never drop it.
        if (incidentId is { } iid)
        {
            var i = await db.Incidents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == iid && x.OrganizationId == org, ct);
            if (i is null) return null;
            sb.Append($"\n## Incident in question\n{i.Severity} | {i.Status} | started {i.StartedAt:u} | resolved {i.ResolvedAt:u} | {i.Title}\n");
            foreach (var e in await db.AlertEvents.AsNoTracking().Where(e => e.IncidentId == iid && e.OrganizationId == org).OrderBy(e => e.Id).Take(20).ToListAsync(ct))
                sb.Append($"- {e.Timestamp:u} {e.Kind}: {e.Message}\n");
        }
        if (securityEventId is { } sid)
        {
            var e = await db.SecurityEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == sid && x.OrganizationId == org, ct);
            if (e is null) return null;
            sb.Append($"\n## Security event in question\n{e.Severity} {e.Category} | {e.Title} | seen {e.Count} times, last {e.LastSeen:u} | source {e.SourceIp}\nEvidence: {e.Evidence}\n");
        }
        if (traceId is not null)
        {
            var spans = await db.Spans.AsNoTracking().Where(s => s.OrganizationId == org && s.TraceId == traceId).OrderBy(s => s.StartTime).Take(200).ToListAsync(ct);
            if (spans.Count == 0) return null;
            sb.Append("\n## Trace in question (service | operation | ms | status)\n");
            foreach (var s in spans) sb.Append($"- {s.Service} | {s.Name} | {s.DurationMs:0.#} | {(s.StatusCode == 2 ? "ERROR " + s.StatusMessage : "ok")}\n");
        }

        var stats = await logs.StatsAsync(new LogQuery { OrganizationId = org, From = from, To = to }, Math.Max(60, hours * 3600 / 24), ct);
        sb.Append($"\n## Logs\nTotal {stats.Total}. By level: {string.Join(", ", stats.Levels.Select(l => $"{l.Level} {l.Count}"))}\n");
        foreach (var p in stats.Patterns.Take(20)) sb.Append($"- {p.Count}x {p.Level} [{p.Service}] {p.Sample}\n");

        foreach (var type in new[] { ReportType.Incidents, ReportType.Performance, ReportType.Security, ReportType.Infrastructure })
        {
            var report = await reports.BuildAsync(org, type, from, to, ct);
            foreach (var section in report.Sections.Where(s => s.Rows.Count > 0))
            {
                sb.Append($"\n## {report.Title}: {section.Title}\n{string.Join(" | ", section.Columns)}\n");
                foreach (var row in section.Rows.Take(20)) sb.AppendJoin(" | ", row).Append('\n');
            }
        }
        return sb.Length > MaxChars ? sb.ToString(0, MaxChars) + "\n(truncated)" : sb.ToString();
    }
}
