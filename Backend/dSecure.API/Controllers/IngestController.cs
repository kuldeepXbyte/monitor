using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Contracts;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

/// <summary>
/// Telemetry ingestion for monitored applications. Authenticated with an application API key;
/// organization and application are derived from the key, never from the payload.
/// </summary>
[ApiController]
[Route("api/ingest")]
[Authorize(AuthenticationSchemes = ApiKeys.Scheme)]
[EnableRateLimiting("ingest")]
public sealed class IngestController(ILogStore logs, AppDbContext db, ILogger<IngestController> log, SecurityMonitoring.SecurityDetector detector) : ControllerBase
{
    private const int MaxPropertiesJsonLength = 16_000;
    private const int MaxFutureSkewMinutes = 10;

    /// <summary>Stores a batch of logs. Returns 202 only after the batch is durably written.</summary>
    [HttpPost("logs")]
    [RequestSizeLimit(2_000_000)]
    public async Task<ActionResult<IngestResponse>> IngestLogs(IngestLogsRequest req, CancellationToken ct)
    {
        if (req.Logs.Count == 0) return BadRequest(new ProblemDetails { Status = 400, Title = "'logs' must contain at least one entry." });

        var orgId = User.OrgId();
        var appId = User.AppId();
        var env = User.FindFirst(Claims.Env)?.Value;
        var now = DateTime.UtcNow;

        var entries = new List<LogEntry>(req.Logs.Count);
        foreach (var item in req.Logs)
        {
            if (string.IsNullOrWhiteSpace(item.Message)) continue;

            var ts = item.Timestamp is { } t ? t.ToUtc() : now;
            if (ts > now.AddMinutes(MaxFutureSkewMinutes)) ts = now; // misconfigured client clock

            entries.Add(new LogEntry
            {
                OrganizationId = orgId,
                ApplicationId = appId,
                Timestamp = ts,
                Level = ParseLevel(item.Level),
                Message = Clean(item.Message, 16_000)!,
                Service = CleanLine(item.Service, 200),
                Host = CleanLine(item.Host, 200),
                Environment = env,
                Exception = Clean(item.Exception, 32_000),
                TraceId = CleanLine(item.TraceId, 64),
                SpanId = CleanLine(item.SpanId, 32),
                PropertiesJson = SerializeProperties(item.Properties),
            });
        }

        if (entries.Count == 0) return BadRequest(new ProblemDetails { Status = 400, Title = "No log entry had a message." });

        await logs.AppendAsync(entries, ct);
        await detector.InspectLogsAsync(orgId, entries, ct);
        await db.Applications.Where(a => a.Id == appId && a.OrganizationId == orgId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastTelemetryAt, now), ct);

        log.LogDebug("Ingested {Count} logs for application {ApplicationId}", entries.Count, appId);
        return Accepted(new IngestResponse(entries.Count));
    }

    private static LogSeverity ParseLevel(string? level) => level?.Trim().ToLowerInvariant() switch
    {
        "trace" or "verbose" => LogSeverity.Trace,
        "debug" => LogSeverity.Debug,
        "warn" or "warning" => LogSeverity.Warning,
        "error" or "err" => LogSeverity.Error,
        "fatal" or "critical" => LogSeverity.Critical,
        _ => LogSeverity.Information,
    };

    /// <summary>Caps length. Multi-line content (stack traces) is legitimate here; it is stored and rendered as plain text.</summary>
    private static string? Clean(string? s, int max) =>
        s is null ? null : s.Length <= max ? s : s[..max];

    /// <summary>For single-line identifier fields: strips control characters so they cannot forge extra log lines downstream.</summary>
    private static string? CleanLine(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var cleaned = string.Concat(s.Where(c => !char.IsControl(c))).Trim();
        return cleaned.Length == 0 ? null : cleaned.Length <= max ? cleaned : cleaned[..max];
    }

    private static string? SerializeProperties(Dictionary<string, object?>? props)
    {
        if (props is null || props.Count == 0) return null;
        var limited = props.Take(50).ToDictionary(p => p.Key.Length <= 100 ? p.Key : p.Key[..100], p => p.Value);
        var json = JsonSerializer.Serialize(limited);
        return json.Length <= MaxPropertiesJsonLength ? json : null;
    }
}
