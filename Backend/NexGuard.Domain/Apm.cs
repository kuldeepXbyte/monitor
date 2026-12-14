namespace NexGuard.Domain;

/// <summary>
/// Application performance monitoring read model. Everything here is derived from stored spans (and, for error
/// tracking, logs that carry an exception); nothing is written. "Request" means an entry span: a server or consumer
/// span, or any root span.
/// </summary>
public sealed record ApmQuery
{
    public required Guid OrganizationId { get; init; }
    public Guid? ApplicationId { get; init; }
    /// <summary>Exact service name ("(unnamed)" matches spans that carry no service.name).</summary>
    public string? Service { get; init; }
    public required DateTime From { get; init; }
    public required DateTime To { get; init; }
    public int Limit { get; init; } = 50;
}

public enum ApmSort { TotalTime, Calls, AvgLatency, P95, Errors }

public sealed record ServiceStats(
    string Service, Guid ApplicationId, long Requests, long Errors, double AvgMs, double P50Ms, double P95Ms, double P99Ms,
    long Spans, DateTime LastSeen);

public sealed record ServicePoint(DateTime Time, long Requests, long Errors, double AvgMs, double P95Ms);

public sealed record EndpointStats(
    string Service, string Name, string? Method, long Calls, long Errors, double AvgMs, double P50Ms, double P95Ms, double P99Ms,
    double MaxMs, double TotalMs);

public sealed record SlowTransaction(
    string TraceId, string SpanId, string Service, string Name, DateTime StartTime, double DurationMs, double TypicalMs, bool HasError);

public sealed record ErrorGroup(
    string Fingerprint, string Service, string? ExceptionType, string Message, long Occurrences, long Traces,
    DateTime FirstSeen, DateTime LastSeen, string? SampleTraceId, string? SampleStackTrace, string Source);

public sealed record DatabaseStats(
    string System, string? Database, string Statement, long Calls, long Errors, double AvgMs, double P95Ms, double MaxMs,
    double TotalMs, long Services);

public sealed record ExternalStats(
    string Host, long Calls, long Errors, double AvgMs, double P95Ms, double MaxMs, double TotalMs, long Callers, DateTime LastSeen);

public sealed record CodeStats(
    string Service, string Name, string? Location, long Calls, long Errors, double AvgSelfMs, double P95Ms, double MaxMs, double TotalSelfMs);

public enum ServiceMapNodeType { Service, Database, External }

public sealed record ServiceMapNode(string Id, string Label, ServiceMapNodeType Type, long Calls, long Errors, double AvgMs);

public sealed record ServiceMapEdge(string Source, string Target, long Calls, long Errors, double AvgMs);

public sealed record ServiceMap(IReadOnlyList<ServiceMapNode> Nodes, IReadOnlyList<ServiceMapEdge> Edges);

public interface IApmStore
{
    Task<IReadOnlyList<ServiceStats>> ServicesAsync(ApmQuery q, CancellationToken ct);
    Task<IReadOnlyList<ServicePoint>> ServiceSeriesAsync(ApmQuery q, int bucketSeconds, CancellationToken ct);
    Task<IReadOnlyList<EndpointStats>> EndpointsAsync(ApmQuery q, ApmSort sort, CancellationToken ct);
    Task<IReadOnlyList<SlowTransaction>> SlowTransactionsAsync(ApmQuery q, double minDurationMs, CancellationToken ct);
    Task<IReadOnlyList<ErrorGroup>> ErrorsAsync(ApmQuery q, bool mostRecentFirst, CancellationToken ct);
    Task<IReadOnlyList<DatabaseStats>> DatabasesAsync(ApmQuery q, ApmSort sort, CancellationToken ct);
    Task<IReadOnlyList<ExternalStats>> ExternalsAsync(ApmQuery q, ApmSort sort, CancellationToken ct);
    Task<IReadOnlyList<CodeStats>> CodeAsync(ApmQuery q, CancellationToken ct);
    Task<ServiceMap> ServiceMapAsync(ApmQuery q, CancellationToken ct);
}
