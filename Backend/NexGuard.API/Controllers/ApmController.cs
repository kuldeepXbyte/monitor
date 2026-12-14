using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexGuard.API.Security;
using NexGuard.Domain;

namespace NexGuard.API.Controllers;

public sealed record ServiceDto(
    string Service, Guid ApplicationId, long Requests, double RequestsPerMinute, long Errors, double ErrorRate,
    double AvgMs, double P50Ms, double P95Ms, double P99Ms, long Spans, DateTime LastSeen);

public sealed record ServiceSeriesDto(int BucketSeconds, IReadOnlyList<ServicePoint> Points);

/// <summary>
/// Application performance monitoring, read-only and derived from stored spans/logs. All endpoints are scoped to the
/// caller's organization and accept the same window: applicationId, service, from, to (default last hour, max 31 days).
/// </summary>
[ApiController]
[Route("api/apm")]
[Authorize]
public sealed class ApmController(IApmStore apm) : ControllerBase
{
    private static readonly TimeSpan MaxRange = TimeSpan.FromDays(31);

    private bool TryQuery(Guid? applicationId, string? service, DateTime? from, DateTime? to, int limit, out ApmQuery query, out ActionResult? error)
    {
        var end = (to ?? DateTime.UtcNow).ToUtc();
        var start = (from ?? end.AddHours(-1)).ToUtc();
        query = default!;
        error = null;
        if (start >= end) error = BadRequest(new ProblemDetails { Status = 400, Title = "'from' must be before 'to'." });
        else if (end - start > MaxRange) error = BadRequest(new ProblemDetails { Status = 400, Title = "Time range is limited to 31 days." });
        else if (service is { Length: > 200 }) error = BadRequest(new ProblemDetails { Status = 400, Title = "service is too long." });
        if (error is not null) return false;
        query = new ApmQuery
        {
            OrganizationId = User.OrgId(), // always from the token, never from the request
            ApplicationId = applicationId,
            Service = string.IsNullOrWhiteSpace(service) ? null : service.Trim(),
            From = start,
            To = end,
            Limit = Math.Clamp(limit, 1, 200),
        };
        return true;
    }

    /// <summary>Per-service request volume, error rate and latency percentiles (entry spans only).</summary>
    [HttpGet("services")]
    public async Task<ActionResult<IReadOnlyList<ServiceDto>>> Services(
        [FromQuery] Guid? applicationId, [FromQuery] string? service, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int limit = 100, CancellationToken ct = default)
    {
        if (!TryQuery(applicationId, service, from, to, limit, out var q, out var err)) return err!;
        var minutes = Math.Max(1, (q.To - q.From).TotalMinutes);
        var rows = await apm.ServicesAsync(q, ct);
        return rows.Select(s => new ServiceDto(s.Service, s.ApplicationId, s.Requests, s.Requests / minutes, s.Errors,
            s.Requests == 0 ? 0 : (double)s.Errors / s.Requests, s.AvgMs, s.P50Ms, s.P95Ms, s.P99Ms, s.Spans, s.LastSeen)).ToList();
    }

    /// <summary>Throughput, errors and latency over time. Omit bucketSeconds to size buckets to about 120 points.</summary>
    [HttpGet("series")]
    public async Task<ActionResult<ServiceSeriesDto>> Series(
        [FromQuery] Guid? applicationId, [FromQuery] string? service, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int? bucketSeconds = null, CancellationToken ct = default)
    {
        if (!TryQuery(applicationId, service, from, to, 1, out var q, out var err)) return err!;
        var bucket = bucketSeconds ?? Math.Max(10, (int)Math.Ceiling((q.To - q.From).TotalSeconds / 120 / 10) * 10);
        return new ServiceSeriesDto(bucket, await apm.ServiceSeriesAsync(q, bucket, ct));
    }

    /// <summary>Request monitoring: every entry operation (HTTP route, consumer, job) with latency percentiles and errors.</summary>
    [HttpGet("endpoints")]
    public async Task<ActionResult<IReadOnlyList<EndpointStats>>> Endpoints(
        [FromQuery] Guid? applicationId, [FromQuery] string? service, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] ApmSort sort = ApmSort.TotalTime, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (!TryQuery(applicationId, service, from, to, limit, out var q, out var err)) return err!;
        return Ok(await apm.EndpointsAsync(q, sort, ct));
    }

    /// <summary>The slowest requests in the window, each compared with the typical (median) time of the same operation.</summary>
    [HttpGet("slow-transactions")]
    public async Task<ActionResult<IReadOnlyList<SlowTransaction>>> Slow(
        [FromQuery] Guid? applicationId, [FromQuery] string? service, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] double minDurationMs = 0, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (!TryQuery(applicationId, service, from, to, limit, out var q, out var err)) return err!;
        return Ok(await apm.SlowTransactionsAsync(q, minDurationMs, ct));
    }

    /// <summary>Error tracking: exceptions from spans and logs, grouped by service, type and normalised message.</summary>
    [HttpGet("errors")]
    public async Task<ActionResult<IReadOnlyList<ErrorGroup>>> Errors(
        [FromQuery] Guid? applicationId, [FromQuery] string? service, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] bool recent = false, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (!TryQuery(applicationId, service, from, to, limit, out var q, out var err)) return err!;
        return Ok(await apm.ErrorsAsync(q, recent, ct));
    }

    /// <summary>Database monitoring: spans with a db.system attribute, grouped by normalised statement.</summary>
    [HttpGet("database")]
    public async Task<ActionResult<IReadOnlyList<DatabaseStats>>> Database(
        [FromQuery] Guid? applicationId, [FromQuery] string? service, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] ApmSort sort = ApmSort.TotalTime, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (!TryQuery(applicationId, service, from, to, limit, out var q, out var err)) return err!;
        return Ok(await apm.DatabasesAsync(q, sort, ct));
    }

    /// <summary>External service monitoring: outgoing calls to hosts that sent no spans of their own.</summary>
    [HttpGet("external")]
    public async Task<ActionResult<IReadOnlyList<ExternalStats>>> External(
        [FromQuery] Guid? applicationId, [FromQuery] string? service, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] ApmSort sort = ApmSort.TotalTime, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (!TryQuery(applicationId, service, from, to, limit, out var q, out var err)) return err!;
        return Ok(await apm.ExternalsAsync(q, sort, ct));
    }

    /// <summary>Code-level insights: instrumented methods ranked by the time spent in the method itself.</summary>
    [HttpGet("code")]
    public async Task<ActionResult<IReadOnlyList<CodeStats>>> Code(
        [FromQuery] Guid? applicationId, [FromQuery] string? service, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        if (!TryQuery(applicationId, service, from, to, limit, out var q, out var err)) return err!;
        return Ok(await apm.CodeAsync(q, ct));
    }

    /// <summary>Service map: services, databases and external hosts, and who calls whom. The service filter is ignored.</summary>
    [HttpGet("service-map")]
    public async Task<ActionResult<ServiceMap>> Map(
        [FromQuery] Guid? applicationId, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct = default)
    {
        if (!TryQuery(applicationId, null, from, to, 200, out var q, out var err)) return err!;
        return await apm.ServiceMapAsync(q, ct);
    }
}
