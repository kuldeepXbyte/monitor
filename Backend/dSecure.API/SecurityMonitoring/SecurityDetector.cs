using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using dSecure.API.Admin;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.SecurityMonitoring;

/// <summary>
/// Runs the rules over telemetry that has just been stored and merges the findings into <c>security_events</c>.
/// Detection never fails ingestion: the data is already saved, so a failure is logged and shown in Admin → System.
/// </summary>
public sealed class SecurityDetector(
    AppDbContext db, IMemoryCache cache, IOptionsMonitor<SecurityOptions> options, WorkerStatusRegistry status, ILogger<SecurityDetector> log)
{
    private const string Worker = "security-detector";
    /// <summary>Distinct events one batch may write; bounds the database work a hostile batch can cause.</summary>
    private const int MaxEventsPerBatch = 200;

    private sealed record Indicators(IReadOnlyList<(IPNetwork Network, string Source)> Networks, IReadOnlySet<string> Processes);

    public Task InspectLogsAsync(Guid organizationId, IReadOnlyList<LogEntry> entries, CancellationToken ct) =>
        RunAsync(organizationId, _ => entries.SelectMany(ThreatRules.InspectLog), ct,
            entries.Select(e => (Ip: ThreatRules.ClientIp(e.PropertiesJson), e.Service, e.ApplicationId, e.TraceId, At: e.Timestamp)));

    public Task InspectSpansAsync(Guid organizationId, IReadOnlyList<SpanRecord> spans, CancellationToken ct) =>
        RunAsync(organizationId, _ => spans.SelectMany(ThreatRules.InspectSpan), ct,
            spans.Where(s => s.Kind == 2).Select(s => (Ip: ThreatRules.ClientIp(s.AttributesJson), s.Service, s.ApplicationId, TraceId: (string?)s.TraceId, At: s.StartTime)));

    public Task InspectHostAsync(Guid organizationId, Guid applicationId, string host, IReadOnlyList<ProcessInfo> processes, CancellationToken ct) =>
        RunAsync(organizationId, i => ThreatRules.InspectHost(host, applicationId, processes, i.Processes, DateTime.UtcNow), ct);

    public static string CacheKey(Guid? organizationId) => $"threat-indicators:{organizationId}";

    private async Task RunAsync(Guid organizationId, Func<Indicators, IEnumerable<Finding>> inspect, CancellationToken ct,
        IEnumerable<(string? Ip, string? Service, Guid ApplicationId, string? TraceId, DateTime At)>? callers = null)
    {
        if (!options.CurrentValue.Enabled) return;
        try
        {
            var own = await LoadAsync(organizationId, ct);
            var feeds = await LoadAsync(null, ct);
            var found = inspect(own).ToList();
            // Every caller is checked against the block lists, whether or not a rule flagged the request.
            var seen = callers?.Where(c => c.Ip is not null).ToList() ?? [];
            // Addresses a rule took from the message text are callers too.
            var known = seen.Select(c => c.Ip).ToHashSet();
            seen.AddRange(found.Where(f => f.SourceIp is not null && !known.Contains(f.SourceIp)).DistinctBy(f => (f.SourceIp, f.ApplicationId))
                .Select(f => ((string?)f.SourceIp, (string?)f.Resource, f.ApplicationId ?? Guid.Empty, f.TraceId, f.At)));
            var listed = own.Networks.Concat(feeds.Networks).ToList();
            foreach (var c in seen.Where(c => c.Ip is not null).GroupBy(c => (c.Ip, c.ApplicationId)).Select(g => (First: g.First(), Count: g.Count())))
            {
                var ip = IPAddress.Parse(c.First.Ip!);
                var source = listed.FirstOrDefault(n => n.Network.Contains(ip)).Source;
                if (source is null) continue;
                var finding = new Finding("ip-reputation", SecurityCategory.IpReputation, SecuritySeverity.High, $"Request from listed address {c.First.Ip}",
                    $"Listed by {source}.", c.First.Ip, c.First.Service, c.First.ApplicationId, c.First.TraceId, c.First.At);
                found.AddRange(Enumerable.Repeat(finding, c.Count));
            }
            await SaveAsync(organizationId, found, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Threat detection failed for organization {OrganizationId}", organizationId);
            status.Failure(Worker, ex);
        }
    }

    private async Task<Indicators> LoadAsync(Guid? organizationId, CancellationToken ct) =>
        (await cache.GetOrCreateAsync(CacheKey(organizationId), async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60);
            var rows = await db.ThreatIndicators.AsNoTracking().Where(i => i.OrganizationId == organizationId)
                .Select(i => new { i.Type, i.Value, i.Source }).ToListAsync(ct);
            var networks = new List<(IPNetwork, string)>();
            foreach (var r in rows.Where(r => r.Type == IndicatorType.Ip))
                if (ThreatFeeds.TryParseNetwork(r.Value, out var n)) networks.Add((n, r.Source));
            return new Indicators(networks, rows.Where(r => r.Type == IndicatorType.ProcessName).Select(r => r.Value.ToLowerInvariant()).ToHashSet());
        }))!;

    private async Task SaveAsync(Guid organizationId, List<Finding> found, CancellationToken ct)
    {
        if (found.Count == 0) return;
        var merged = found
            .GroupBy(f => Fingerprint(f))
            .Select(g => (Key: g.Key, Finding: g.First(), Count: g.Count(), First: g.Min(x => x.At), Last: g.Max(x => x.At)))
            .OrderByDescending(x => x.Finding.Severity).Take(MaxEventsPerBatch)
            .OrderBy(x => x.Key, StringComparer.Ordinal); // same lock order in every request: no deadlocks

        foreach (var (key, f, count, first, last) in merged)
        {
            var reached = f.Threshold > 0 && count >= f.Threshold;
            var severity = (reached ? f.ThresholdSeverity : f.Severity).ToString();
            var title = Cut(reached ? f.ThresholdTitle ?? f.Title : f.Title, 200)!;
            var raisedSeverity = f.ThresholdSeverity.ToString();
            var raisedTitle = Cut(f.ThresholdTitle ?? f.Title, 200)!;
            var threshold = f.Threshold == 0 ? int.MaxValue : f.Threshold;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO security_events ("OrganizationId", "ApplicationId", "Category", "Severity", "Status", "Title", "Evidence", "SourceIp", "Resource", "TraceId", "Fingerprint", "Count", "FirstSeen", "LastSeen")
                VALUES ({organizationId}, {f.ApplicationId}, {f.Category.ToString()}, {severity}, {nameof(SecurityEventStatus.Open)}, {title}, {f.Evidence}, {f.SourceIp}, {Cut(f.Resource, 200)}, {Cut(f.TraceId, 64)}, {key}, {count}, {first}, {last})
                ON CONFLICT ("OrganizationId", "Fingerprint") DO UPDATE SET
                    "Count" = security_events."Count" + EXCLUDED."Count",
                    "LastSeen" = GREATEST(security_events."LastSeen", EXCLUDED."LastSeen"),
                    "Severity" = CASE WHEN security_events."Count" + EXCLUDED."Count" >= {threshold} THEN {raisedSeverity} ELSE security_events."Severity" END,
                    "Title" = CASE WHEN security_events."Count" + EXCLUDED."Count" >= {threshold} THEN {raisedTitle} ELSE security_events."Title" END
                """, ct);
        }
        status.Success(Worker);
    }

    /// <summary>Same rule, application, source and target inside the same time bucket is the same event.</summary>
    private static string Fingerprint(Finding f)
    {
        var bucket = f.At.Ticks / TimeSpan.FromMinutes(Math.Max(1, f.BucketMinutes)).Ticks;
        // A counting rule follows the source; a signature also follows the service or host it was aimed at.
        var target = f.Threshold > 0 ? "" : f.Resource;
        return TokenService.Sha256Hex($"{f.Rule}|{f.ApplicationId}|{f.SourceIp ?? f.Resource}|{target}|{(f.Rule is "plain-http" or "listed-process" or "malware-process" ? f.Title : "")}|{bucket}");
    }

    private static string? Cut(string? s, int max) => s is null || s.Length <= max ? s : s[..max];
}
