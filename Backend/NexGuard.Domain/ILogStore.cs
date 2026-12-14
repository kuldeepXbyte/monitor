namespace NexGuard.Domain;

public sealed record LogQuery
{
    /// <summary>Required. Every query is scoped to one organization.</summary>
    public required Guid OrganizationId { get; init; }
    public Guid? ApplicationId { get; init; }
    public IReadOnlyCollection<LogSeverity>? Levels { get; init; }
    public string? Search { get; init; }
    public string? Host { get; init; }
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
}
