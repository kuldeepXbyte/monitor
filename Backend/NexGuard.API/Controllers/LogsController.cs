using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using NexGuard.API.Accounts;
using NexGuard.API.Contracts;
using NexGuard.API.Logs;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

/// <summary>The filters every log endpoint (search, stats, export) accepts.</summary>
public sealed class LogFilter
{
    public Guid? ApplicationId { get; set; }
    /// <summary>Comma-separated, e.g. "Error,Critical".</summary>
    public string? Levels { get; set; }
    public string? Search { get; set; }
    public string? Host { get; set; }
    public string? Service { get; set; }
    public string? Environment { get; set; }
    public string? TraceId { get; set; }
    public DateTime? From { get; set; }
    public DateTime? To { get; set; }
}

public sealed record LogStatsDto(
    long Total, IReadOnlyList<LogLevelCount> Levels, IReadOnlyList<LogBucket> Buckets, int BucketSeconds,
    IReadOnlyList<LogServiceCount> Services, IReadOnlyList<LogPattern> Patterns, bool PatternsSampled);

[ApiController]
[Route("api/logs")]
[Authorize]
public sealed class LogsController(ILogStore logs, IAuditLog audit, AppDbContext db, IOptions<LogOptions> options) : ControllerBase
{
    private bool TryQuery(LogFilter f, out LogQuery query, out ActionResult? error, int page = 1, int pageSize = 50)
    {
        query = default!;
        error = null;
        List<LogSeverity>? levelList = null;
        if (!string.IsNullOrWhiteSpace(f.Levels))
        {
            levelList = [];
            foreach (var part in f.Levels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Enum.TryParse<LogSeverity>(part, ignoreCase: true, out var lvl))
                {
                    error = BadRequest(new ProblemDetails { Status = 400, Title = $"Unknown log level '{part}'." });
                    return false;
                }
                levelList.Add(lvl);
            }
        }

        query = new LogQuery
        {
            OrganizationId = User.OrgId(), // from the token only
            ApplicationId = f.ApplicationId,
            Levels = levelList,
            Search = f.Search is { Length: > 200 } ? f.Search[..200] : f.Search,
            Host = f.Host,
            Service = f.Service,
            Environment = f.Environment,
            TraceId = f.TraceId is { Length: > 64 } ? f.TraceId[..64] : f.TraceId,
            From = f.From?.ToUtc(),
            To = f.To?.ToUtc(),
            Page = page,
            PageSize = pageSize,
        };
        return true;
    }

    [HttpGet]
    public async Task<ActionResult<PagedResult<LogDto>>> Search([FromQuery] LogFilter f, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        if (!TryQuery(f, out var q, out var err, page, pageSize)) return err!;
        var result = await logs.SearchAsync(q, ct);
        return new PagedResult<LogDto>(result.Items.Select(ToDto).ToList(), result.Page, result.PageSize, result.Total);
    }

    /// <summary>
    /// Log analytics for the same filters: volume by level over time, level totals, noisiest services and the most frequent
    /// warning/error patterns. Omit bucketSeconds to size buckets to about 60 bars.
    /// </summary>
    [HttpGet("stats")]
    public async Task<ActionResult<LogStatsDto>> Stats([FromQuery] LogFilter f, [FromQuery] int? bucketSeconds = null, CancellationToken ct = default)
    {
        if (!TryQuery(f, out var q, out var err)) return err!;
        // A window is needed to place buckets; without one, use the last 24 hours.
        var to = (q.To ?? DateTime.UtcNow);
        var from = q.From ?? to.AddHours(-24);
        if (from >= to) return BadRequest(new ProblemDetails { Status = 400, Title = "'from' must be before 'to'." });
        if (to - from > TimeSpan.FromDays(400)) return BadRequest(new ProblemDetails { Status = 400, Title = "Analytics window is limited to 400 days." });
        var bucket = bucketSeconds ?? Math.Max(10, (int)Math.Ceiling((to - from).TotalSeconds / 60 / 10) * 10);

        var s = await logs.StatsAsync(q with { From = from, To = to }, bucket, ct);
        return new LogStatsDto(s.Total, s.Levels, s.Buckets, s.BucketSeconds, s.Services, s.Patterns, s.PatternsSampled);
    }

    /// <summary>Distinct services, hosts and environments, to fill the filter drop-downs.</summary>
    [HttpGet("facets")]
    public async Task<LogFacets> Facets([FromQuery] Guid? applicationId, [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct = default) =>
        await logs.FacetsAsync(User.OrgId(), applicationId, from?.ToUtc(), to?.ToUtc(), ct);

    /// <summary>
    /// Downloads the logs matching the filters as CSV or NDJSON, newest first, up to <c>Logs:MaxExportRows</c>.
    /// The response header <c>X-Export-Truncated</c> says whether more rows matched than were exported. Each export is audited.
    /// </summary>
    [HttpGet("export")]
    public async Task<IActionResult> Export([FromQuery] LogFilter f, [FromQuery] string format = "csv", CancellationToken ct = default)
    {
        var csv = format.Equals("csv", StringComparison.OrdinalIgnoreCase);
        if (!csv && !format.Equals("ndjson", StringComparison.OrdinalIgnoreCase))
            return BadRequest(new ProblemDetails { Status = 400, Title = "format must be 'csv' or 'ndjson'." });
        if (!TryQuery(f, out var q, out var err)) return err!;

        var max = Math.Clamp(options.Value.MaxExportRows, 1, 1_000_000);
        var truncated = await logs.CountUpToAsync(q, max + 1, ct) > max;

        audit.Record(q.OrganizationId, AuditActions.LogsExported, "logs", null,
            $"{(csv ? "csv" : "ndjson")}{(truncated ? $", first {max} rows" : "")}; filters: {Describe(f)}");
        await db.SaveChangesAsync(ct);

        Response.ContentType = csv ? "text/csv; charset=utf-8" : "application/x-ndjson; charset=utf-8";
        Response.Headers.ContentDisposition = $"attachment; filename=\"nexguard-logs-{DateTime.UtcNow:yyyyMMdd-HHmmss}.{(csv ? "csv" : "ndjson")}\"";
        Response.Headers["X-Export-Truncated"] = truncated ? "true" : "false";
        Response.Headers["X-Export-Max-Rows"] = max.ToString(CultureInfo.InvariantCulture);
        Response.Headers.CacheControl = "no-store";

        await using var writer = new StreamWriter(Response.Body, new UTF8Encoding(false), leaveOpen: true);
        if (csv) await writer.WriteLineAsync(LogExport.CsvHeader);
        await foreach (var l in logs.StreamAsync(q, max, ct))
            await writer.WriteLineAsync(csv ? LogExport.CsvRow(l) : LogExport.NdjsonRow(l));
        await writer.FlushAsync(ct);
        return new EmptyResult();
    }

    private static string Describe(LogFilter f)
    {
        var parts = new List<string>();
        void Add(string k, object? v) { if (v is not null && !string.IsNullOrWhiteSpace(v.ToString())) parts.Add($"{k}={v}"); }
        Add("app", f.ApplicationId); Add("levels", f.Levels); Add("search", f.Search is { Length: > 60 } ? f.Search[..60] + "…" : f.Search);
        Add("service", f.Service); Add("env", f.Environment); Add("host", f.Host); Add("trace", f.TraceId);
        Add("from", f.From?.ToUniversalTime().ToString("o")); Add("to", f.To?.ToUniversalTime().ToString("o"));
        return parts.Count == 0 ? "none" : string.Join(' ', parts);
    }

    private static LogDto ToDto(LogEntry l) => new(
        l.Id, l.ApplicationId, DateTime.SpecifyKind(l.Timestamp, DateTimeKind.Utc), l.Level, l.Message, l.Service, l.Host, l.Environment,
        l.Exception, l.TraceId, l.SpanId,
        l.PropertiesJson is null ? null : JsonSerializer.Deserialize<JsonElement>(l.PropertiesJson));
}
