using Microsoft.EntityFrameworkCore;
using NexGuard.Domain;

namespace NexGuard.Infrastructure;

public sealed class PostgresTraceStore(AppDbContext db) : ITraceStore
{
    public async Task AppendAsync(IReadOnlyList<SpanRecord> spans, CancellationToken ct)
    {
        if (spans.Count == 0) return;
        db.Spans.AddRange(spans);
        await db.SaveChangesAsync(ct);
    }

    public async Task<PagedResult<TraceSummary>> SearchAsync(TraceQuery q, CancellationToken ct)
    {
        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, 100);

        // Step 1: which traces match? Filters apply to spans, then collapse to distinct trace ids.
        var spans = db.Spans.AsNoTracking().Where(s => s.OrganizationId == q.OrganizationId); // tenant scope first
        if (q.ApplicationId is { } appId) spans = spans.Where(s => s.ApplicationId == appId);
        if (!string.IsNullOrWhiteSpace(q.Service)) { var svc = q.Service.Trim(); spans = spans.Where(s => s.Service == svc); }
        if (!string.IsNullOrWhiteSpace(q.TraceId)) { var id = q.TraceId.Trim().ToLowerInvariant(); spans = spans.Where(s => s.TraceId == id); }
        if (q.ErrorsOnly) spans = spans.Where(s => s.StatusCode == 2);
        if (q.From is { } from) spans = spans.Where(s => s.StartTime >= from);
        if (q.To is { } to) spans = spans.Where(s => s.StartTime <= to);
        if (q.MinDurationMs is { } min) spans = spans.Where(s => s.ParentSpanId == null && s.DurationMs >= min);

        var matching = spans.Select(s => s.TraceId).Distinct();
        var total = await matching.LongCountAsync(ct);

        // Step 2: aggregate whole traces (not just the matching spans) for the requested page.
        var rows = await db.Spans.AsNoTracking()
            .Where(s => s.OrganizationId == q.OrganizationId && matching.Contains(s.TraceId))
            .GroupBy(s => s.TraceId)
            .Select(g => new
            {
                TraceId = g.Key,
                Start = g.Min(s => s.StartTime),
                End = g.Max(s => s.EndTime),
                Count = g.Count(),
                HasError = g.Any(s => s.StatusCode == 2),
            })
            .OrderByDescending(x => x.Start)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);

        var ids = rows.Select(r => r.TraceId).ToList();
        var roots = await db.Spans.AsNoTracking()
            .Where(s => s.OrganizationId == q.OrganizationId && ids.Contains(s.TraceId) && s.ParentSpanId == null)
            .Select(s => new { s.TraceId, s.Name, s.Service })
            .ToListAsync(ct);
        // PostgreSQL has no min(uuid), so the owning application comes from its own small query.
        var appByTrace = (await db.Spans.AsNoTracking()
            .Where(s => s.OrganizationId == q.OrganizationId && ids.Contains(s.TraceId))
            .Select(s => new { s.TraceId, s.ApplicationId }).Distinct().ToListAsync(ct))
            .GroupBy(x => x.TraceId).ToDictionary(g => g.Key, g => g.First().ApplicationId);
        var rootByTrace = roots.GroupBy(r => r.TraceId).ToDictionary(g => g.Key, g => g.First());

        var items = rows.Select(r =>
        {
            rootByTrace.TryGetValue(r.TraceId, out var root);
            return new TraceSummary(r.TraceId, appByTrace.GetValueOrDefault(r.TraceId), root?.Name ?? "(root span not received)", root?.Service,
                DateTime.SpecifyKind(r.Start, DateTimeKind.Utc), (r.End - r.Start).TotalMilliseconds, r.Count, r.HasError);
        }).ToList();

        return new PagedResult<TraceSummary>(items, page, pageSize, total);
    }

    public async Task<IReadOnlyList<SpanRecord>> GetTraceAsync(Guid organizationId, string traceId, CancellationToken ct) =>
        await db.Spans.AsNoTracking()
            .Where(s => s.OrganizationId == organizationId && s.TraceId == traceId.ToLowerInvariant())
            .OrderBy(s => s.StartTime).Take(5000)
            .ToListAsync(ct);
}
