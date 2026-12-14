using Microsoft.EntityFrameworkCore;
using Npgsql;
using NexGuard.Domain;

namespace NexGuard.Infrastructure;

public sealed class PostgresMetricStore(AppDbContext db) : IMetricStore
{
    public async Task AppendAsync(IReadOnlyList<MetricPoint> points, CancellationToken ct)
    {
        if (points.Count == 0) return;
        db.MetricPoints.AddRange(points);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<MetricName>> ListNamesAsync(Guid organizationId, Guid? applicationId, CancellationToken ct)
    {
        var q = db.MetricPoints.AsNoTracking().Where(m => m.OrganizationId == organizationId);
        if (applicationId is { } id) q = q.Where(m => m.ApplicationId == id);
        var rows = await q.GroupBy(m => new { m.Name, m.Type, m.Unit }).Select(g => g.Key).OrderBy(k => k.Name).Take(1000).ToListAsync(ct);
        return rows.Select(r => new MetricName(r.Name, r.Type, r.Unit)).ToList();
    }

    private sealed class Row { public DateTime Time { get; set; } public double Value { get; set; } }

    public async Task<IReadOnlyList<SeriesPoint>> QueryAsync(MetricQuery q, CancellationToken ct)
    {
        // The aggregate function comes from a closed enum, never from user text.
        var fn = q.Aggregation switch
        {
            MetricAggregation.Sum => "sum(\"Value\")",
            MetricAggregation.Min => "min(\"Value\")",
            MetricAggregation.Max => "max(\"Value\")",
            MetricAggregation.Count => "count(*)::double precision",
            _ => "avg(\"Value\")",
        };
        var bucket = Math.Clamp(q.BucketSeconds, 1, 86_400);

        var sql = $"""
            SELECT to_timestamp(floor(extract(epoch from "Timestamp") / @bucket) * @bucket) AS "Time", {fn} AS "Value"
            FROM metric_points
            WHERE "OrganizationId" = @org AND "Name" = @name AND "Timestamp" >= @from AND "Timestamp" <= @to
              AND (@app::uuid IS NULL OR "ApplicationId" = @app::uuid)
            GROUP BY 1 ORDER BY 1
            LIMIT 5000
            """;
        var rows = await db.Database.SqlQueryRaw<Row>(sql,
            new NpgsqlParameter("bucket", (double)bucket),
            new NpgsqlParameter("org", q.OrganizationId),
            new NpgsqlParameter("name", q.Name),
            new NpgsqlParameter("from", DateTime.SpecifyKind(q.From, DateTimeKind.Utc)),
            new NpgsqlParameter("to", DateTime.SpecifyKind(q.To, DateTimeKind.Utc)),
            new NpgsqlParameter("app", (object?)q.ApplicationId ?? DBNull.Value) { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid })
            .ToListAsync(ct);
        return rows.Select(r => new SeriesPoint(DateTime.SpecifyKind(r.Time, DateTimeKind.Utc), r.Value)).ToList();
    }
}
