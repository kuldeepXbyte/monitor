namespace NexGuard.Domain;

public class SpanRecord
{
    public long Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ApplicationId { get; set; }
    public string TraceId { get; set; } = "";
    public string SpanId { get; set; } = "";
    public string? ParentSpanId { get; set; }
    public string Name { get; set; } = "";
    public string? Service { get; set; }
    /// <summary>OTLP SpanKind: 0 unspecified, 1 internal, 2 server, 3 client, 4 producer, 5 consumer.</summary>
    public int Kind { get; set; }
    public DateTime StartTime { get; set; }
    public DateTime EndTime { get; set; }
    public double DurationMs { get; set; }
    /// <summary>OTLP status: 0 unset, 1 ok, 2 error.</summary>
    public int StatusCode { get; set; }
    public string? StatusMessage { get; set; }
    public string? AttributesJson { get; set; }
    public string? EventsJson { get; set; }
}

public class MetricPoint
{
    public long Id { get; set; }
    public Guid OrganizationId { get; set; }
    public Guid ApplicationId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Gauge, Counter (monotonic sum) or Histogram.</summary>
    public string Type { get; set; } = "Gauge";
    public string? Unit { get; set; }
    public string? Service { get; set; }
    public DateTime Timestamp { get; set; }
    /// <summary>Gauge/Counter: the value. Histogram: the mean of the interval (sum / count).</summary>
    public double Value { get; set; }
    public long? Count { get; set; }
    public string? AttributesJson { get; set; }
}

public sealed record TraceQuery
{
    public required Guid OrganizationId { get; init; }
    public Guid? ApplicationId { get; init; }
    public string? Service { get; init; }
    public string? TraceId { get; init; }
    public bool ErrorsOnly { get; init; }
    public double? MinDurationMs { get; init; }
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
}

public sealed record TraceSummary(
    string TraceId, Guid ApplicationId, string RootName, string? Service,
    DateTime StartTime, double DurationMs, int SpanCount, bool HasError);

public interface ITraceStore
{
    Task AppendAsync(IReadOnlyList<SpanRecord> spans, CancellationToken ct);
    Task<PagedResult<TraceSummary>> SearchAsync(TraceQuery query, CancellationToken ct);
    Task<IReadOnlyList<SpanRecord>> GetTraceAsync(Guid organizationId, string traceId, CancellationToken ct);
}

public enum MetricAggregation { Avg, Sum, Min, Max, Count }

public sealed record MetricQuery
{
    public required Guid OrganizationId { get; init; }
    public required string Name { get; init; }
    public Guid? ApplicationId { get; init; }
    public required DateTime From { get; init; }
    public required DateTime To { get; init; }
    public MetricAggregation Aggregation { get; init; } = MetricAggregation.Avg;
    public int BucketSeconds { get; init; } = 60;
}

public sealed record MetricName(string Name, string Type, string? Unit);
public sealed record SeriesPoint(DateTime Time, double Value);

public interface IMetricStore
{
    Task AppendAsync(IReadOnlyList<MetricPoint> points, CancellationToken ct);
    Task<IReadOnlyList<MetricName>> ListNamesAsync(Guid organizationId, Guid? applicationId, CancellationToken ct);
    Task<IReadOnlyList<SeriesPoint>> QueryAsync(MetricQuery query, CancellationToken ct);
}
