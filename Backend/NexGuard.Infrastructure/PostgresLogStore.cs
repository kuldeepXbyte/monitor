using Microsoft.EntityFrameworkCore;
using NexGuard.Domain;

namespace NexGuard.Infrastructure;

public sealed class PostgresLogStore(AppDbContext db) : ILogStore
{
    public async Task AppendAsync(IReadOnlyList<LogEntry> entries, CancellationToken ct)
    {
        if (entries.Count == 0) return;
        db.Logs.AddRange(entries);
        await db.SaveChangesAsync(ct);
    }

    public async Task<PagedResult<LogEntry>> SearchAsync(LogQuery q, CancellationToken ct)
    {
        var page = Math.Max(1, q.Page);
        var pageSize = Math.Clamp(q.PageSize, 1, 200);

        // Tenant scope is applied first and unconditionally.
        IQueryable<LogEntry> query = db.Logs.AsNoTracking().Where(l => l.OrganizationId == q.OrganizationId);

        if (q.ApplicationId is { } appId) query = query.Where(l => l.ApplicationId == appId);
        if (q.Levels is { Count: > 0 } levels) query = query.Where(l => levels.Contains(l.Level));
        if (q.From is { } from) query = query.Where(l => l.Timestamp >= from);
        if (q.To is { } to) query = query.Where(l => l.Timestamp <= to);
        if (!string.IsNullOrWhiteSpace(q.Host)) { var host = q.Host.Trim(); query = query.Where(l => l.Host == host); }
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var term = q.Search.Trim().ToLower();
            query = query.Where(l => l.Message.ToLower().Contains(term)
                                     || (l.Exception != null && l.Exception.ToLower().Contains(term))
                                     || (l.TraceId != null && l.TraceId == term));
        }

        var total = await query.LongCountAsync(ct);
        var items = await query
            .OrderByDescending(l => l.Timestamp).ThenByDescending(l => l.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);

        return new PagedResult<LogEntry>(items, page, pageSize, total);
    }
}
