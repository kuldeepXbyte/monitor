namespace NexGuard.Domain;

public sealed record LogQuery
{
    /// <summary>Required. Every query is scoped to one organization.</summary>
    public required Guid OrganizationId { get; init; }
    public Guid? ApplicationId { get; init; }
    public IReadOnlyCollection<LogSeverity>? Levels { get; init; }
    public string? Search { get; init; }
    public string? Host { get; init; }
    public string? Service { get; init; }
    public string? Environment { get; init; }
    /// <summary>Exact (case-insensitive) trace id: the logs written while handling one trace.</summary>
    public string? TraceId { get; init; }
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 50;
}

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long Total);

/// <summary>
/// Storage abstraction for log telemetry. PostgreSQL implements it for the MVP;
/// a ClickHouse implementation can replace it without touching callers.
/// </summary>
public interface ILogStore
{
    Task AppendAsync(IReadOnlyList<LogEntry> entries, CancellationToken ct);
    Task<PagedResult<LogEntry>> SearchAsync(LogQuery query, CancellationToken ct);
    /// <summary>Matching logs newest first, streamed from the database; at most <paramref name="max"/> rows. Ignores paging.</summary>
    IAsyncEnumerable<LogEntry> StreamAsync(LogQuery query, int max, CancellationToken ct);
    /// <summary>Number of matching logs, counting no further than <paramref name="cap"/>. Ignores paging.</summary>
    Task<int> CountUpToAsync(LogQuery query, int cap, CancellationToken ct);
    Task<LogStats> StatsAsync(LogQuery query, int bucketSeconds, CancellationToken ct);
    /// <summary>Distinct service, host and environment values in the window (for filter drop-downs). Ignores the other filters.</summary>
    Task<LogFacets> FacetsAsync(Guid organizationId, Guid? applicationId, DateTime? from, DateTime? to, CancellationToken ct);
}

public sealed record LogLevelCount(LogSeverity Level, long Count);
public sealed record LogBucket(DateTime Time, IReadOnlyList<LogLevelCount> Levels);
public sealed record LogServiceCount(string Service, long Total, long Errors);
/// <summary>A group of similar warning/error messages (numbers and ids stripped).</summary>
public sealed record LogPattern(string Pattern, string Sample, LogSeverity Level, long Count, string? Service, DateTime LastSeen);
public sealed record LogStats(
    long Total, IReadOnlyList<LogLevelCount> Levels, IReadOnlyList<LogBucket> Buckets, int BucketSeconds,
    IReadOnlyList<LogServiceCount> Services, IReadOnlyList<LogPattern> Patterns, bool PatternsSampled);
public sealed record LogFacets(IReadOnlyList<string> Services, IReadOnlyList<string> Hosts, IReadOnlyList<string> Environments);
