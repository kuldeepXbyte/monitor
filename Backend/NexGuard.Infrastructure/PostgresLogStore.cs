using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NexGuard.Domain;

namespace NexGuard.Infrastructure;

public sealed partial class PostgresLogStore(AppDbContext db) : ILogStore
{
    /// <summary>Error patterns are computed from the newest warnings/errors only, so a huge window stays cheap.</summary>
    private const int PatternSampleRows = 5000;
    private const int MaxFacetValues = 200;

    public async Task AppendAsync(IReadOnlyList<LogEntry> entries, CancellationToken ct)
    {
        if (entries.Count == 0) return;
        db.Logs.AddRange(entries);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>The one place filters are applied (search, export, count, analytics). Tenant scope comes first and is unconditional.</summary>
    private IQueryable<LogEntry> Filtered(LogQuery q)
    {
        IQueryable<LogEntry> query = db.Logs.AsNoTracking().Where(l => l.OrganizationId == q.OrganizationId);

        if (q.ApplicationId is { } appId) query = query.Where(l => l.ApplicationId == appId);
        if (q.Levels is { Count: > 0 } levels) query = query.Where(l => levels.Contains(l.Level));
        if (q.From is { } from) query = query.Where(l => l.Timestamp >= from);
        if (q.To is { } to) query = query.Where(l => l.Timestamp <= to);
        if (!string.IsNullOrWhiteSpace(q.Host)) { var host = q.Host.Trim(); query = query.Where(l => l.Host == host); }
        if (!string.IsNullOrWhiteSpace(q.Service)) { var svc = q.Service.Trim(); query = query.Where(l => l.Service == svc); }
        if (!string.IsNullOrWhiteSpace(q.Environment)) { var env = q.Environment.Trim(); query = query.Where(l => l.Environment == env); }
        if (!string.IsNullOrWhiteSpace(q.TraceId)) { var id = q.TraceId.Trim().ToLowerInvariant(); query = query.Where(l => l.TraceId == id); }
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = q.Search.Trim().ToLower();
            query = query.Where(l => l.Message.ToLower().Contains(term)
                                     || (l.Exception != null && l.Exception.ToLower().Contains(term))
                                     || (l.TraceId != null && l.TraceId == term));
        }
        return query;
    }

    public async Task<PagedResult<LogEntry>> SearchAsync(LogQuery q, CancellationToken ct)
    {
        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, 200);
        var query = Filtered(q);

        var total = await query.LongCountAsync(ct);
        var items = await query
            .OrderByDescending(l => l.Timestamp).ThenByDescending(l => l.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<LogEntry>(items, page, pageSize, total);
    }

    public async IAsyncEnumerable<LogEntry> StreamAsync(LogQuery q, int max, [EnumeratorCancellation] CancellationToken ct)
    {
        var rows = Filtered(q).OrderByDescending(l => l.Timestamp).ThenByDescending(l => l.Id).Take(Math.Max(0, max)).AsAsyncEnumerable();
        await foreach (var row in rows.WithCancellation(ct)) yield return row;
    }

    public Task<int> CountUpToAsync(LogQuery q, int cap, CancellationToken ct) =>
        Filtered(q).Take(Math.Max(0, cap)).CountAsync(ct);

    public async Task<LogStats> StatsAsync(LogQuery q, int bucketSeconds, CancellationToken ct)
    {
        var query = Filtered(q);
        var bucket = Math.Clamp(bucketSeconds, 1, 86_400);
        // Buckets are aligned to the window start so they line up with what the caller asked for.
        var origin = q.From ?? DateTime.UnixEpoch;

        var levels = await query.GroupBy(l => l.Level).Select(g => new { g.Key, Count = g.LongCount() }).ToListAsync(ct);

        var cells = await query
            .GroupBy(l => new { l.Level, Slot = (long)Math.Floor((l.Timestamp - origin).TotalSeconds / bucket) })
            .Select(g => new { g.Key.Level, g.Key.Slot, Count = g.LongCount() })
            .ToListAsync(ct);
        var buckets = cells.GroupBy(c => c.Slot).OrderBy(g => g.Key)
            .Select(g => new LogBucket(DateTime.SpecifyKind(origin.AddSeconds(g.Key * bucket), DateTimeKind.Utc),
                g.OrderBy(c => c.Level).Select(c => new LogLevelCount(c.Level, c.Count)).ToList()))
            .ToList();

        var services = await query
            .GroupBy(l => l.Service ?? "(unnamed)")
            .Select(g => new { Service = g.Key, Total = g.LongCount(), Errors = g.LongCount(l => l.Level >= LogSeverity.Error) })
            .OrderByDescending(x => x.Total).Take(10).ToListAsync(ct);

        // Patterns: newest warnings/errors, grouped in memory after stripping numbers and ids.
        var recent = await query.Where(l => l.Level >= LogSeverity.Warning)
            .OrderByDescending(l => l.Timestamp).Take(PatternSampleRows + 1)
            .Select(l => new { l.Message, l.Level, l.Service, l.Timestamp })
            .ToListAsync(ct);
        var sampled = recent.Count > PatternSampleRows;
        var patterns = recent.Take(PatternSampleRows)
            .GroupBy(l => (Pattern: Normalize(l.Message), l.Service))
            .Select(g => new LogPattern(g.Key.Pattern, Truncate(g.First().Message, 300), g.Max(l => l.Level), g.LongCount(), g.Key.Service, g.Max(l => l.Timestamp)))
            .OrderByDescending(p => p.Count).ThenByDescending(p => p.LastSeen).Take(10).ToList();

        return new LogStats(
            levels.Sum(l => l.Count),
            levels.OrderBy(l => l.Key).Select(l => new LogLevelCount(l.Key, l.Count)).ToList(),
            buckets, bucket,
            services.Select(s => new LogServiceCount(s.Service, s.Total, s.Errors)).ToList(),
            patterns.Select(p => p with { LastSeen = DateTime.SpecifyKind(p.LastSeen, DateTimeKind.Utc) }).ToList(),
            sampled);
    }

    public async Task<LogFacets> FacetsAsync(Guid organizationId, Guid? applicationId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var q = db.Logs.AsNoTracking().Where(l => l.OrganizationId == organizationId);
        if (applicationId is { } app) q = q.Where(l => l.ApplicationId == app);
        if (from is { } f) q = q.Where(l => l.Timestamp >= f);
        if (to is { } t) q = q.Where(l => l.Timestamp <= t);

        var services = await q.Where(l => l.Service != null).Select(l => l.Service!).Distinct().OrderBy(x => x).Take(MaxFacetValues).ToListAsync(ct);
        var hosts = await q.Where(l => l.Host != null).Select(l => l.Host!).Distinct().OrderBy(x => x).Take(MaxFacetValues).ToListAsync(ct);
        var envs = await q.Where(l => l.Environment != null).Select(l => l.Environment!).Distinct().OrderBy(x => x).Take(MaxFacetValues).ToListAsync(ct);
        return new LogFacets(services, hosts, envs);
    }

    // ------------------------------------------------------------------ patterns
    [GeneratedRegex(@"[0-9a-fA-F]+(-[0-9a-fA-F]+){2,}|0x[0-9a-fA-F]+|[0-9]+(\.[0-9]+)?")]
    private static partial Regex Variable();

    /// <summary>"User 42 failed after 3.5s (id 9f1c-…)" and "User 7 failed after 12s (id …)" become the same pattern.</summary>
    internal static string Normalize(string message)
    {
        var firstLine = message.AsSpan().TrimStart();
        var nl = firstLine.IndexOfAny('\r', '\n');
        if (nl >= 0) firstLine = firstLine[..nl];
        return Truncate(Variable().Replace(firstLine.ToString(), "#"), 200);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
