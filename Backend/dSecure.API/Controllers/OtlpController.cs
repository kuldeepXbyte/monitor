using Google.Protobuf;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Otlp;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;

namespace dSecure.API.Controllers;

/// <summary>
/// Standard OTLP/HTTP (protobuf) receiver. Any OpenTelemetry SDK or Collector can export here:
///   endpoint = https://host   (the exporter appends /v1/traces, /v1/metrics, /v1/logs)
///   headers  = X-API-Key=nxm_...      protocol = http/protobuf
/// A 200 is returned only after the data is durably stored.
/// </summary>
[ApiController]
[Authorize(AuthenticationSchemes = ApiKeys.Scheme)]
[EnableRateLimiting("ingest")]
public sealed class OtlpController(ILogStore logs, ITraceStore traces, IMetricStore metrics, AppDbContext db, SecurityMonitoring.SecurityDetector detector) : ControllerBase
{
    private const int MaxDecompressedBytes = 8_000_000;

    [HttpPost("/v1/traces")]
    [RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> Traces(CancellationToken ct)
    {
        if (await ReadAsync(ExportTraceServiceRequest.Parser, ct) is not { } req) return BadOtlp();
        var spans = OtlpMapper.ToSpans(req, Ctx());
        await traces.AppendAsync(spans, ct);
        await detector.InspectSpansAsync(User.OrgId(), spans, ct);
        await TouchAsync(ct);
        return Proto(new ExportTraceServiceResponse());
    }

    [HttpPost("/v1/metrics")]
    [RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> Metrics(CancellationToken ct)
    {
        if (await ReadAsync(ExportMetricsServiceRequest.Parser, ct) is not { } req) return BadOtlp();
        await metrics.AppendAsync(OtlpMapper.ToMetricPoints(req, Ctx()), ct);
        await TouchAsync(ct);
        return Proto(new ExportMetricsServiceResponse());
    }

    [HttpPost("/v1/logs")]
    [RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> Logs(CancellationToken ct)
    {
        if (await ReadAsync(ExportLogsServiceRequest.Parser, ct) is not { } req) return BadOtlp();
        var entries = OtlpMapper.ToLogs(req, Ctx());
        await logs.AppendAsync(entries, ct);
        await detector.InspectLogsAsync(User.OrgId(), entries, ct);
        await TouchAsync(ct);
        return Proto(new ExportLogsServiceResponse());
    }

    private IngestContext Ctx() => new(User.OrgId(), User.AppId(), User.FindFirst(Claims.Env)?.Value);

    private Task TouchAsync(CancellationToken ct)
    {
        var appId = User.AppId();
        var orgId = User.OrgId();
        var now = DateTime.UtcNow;
        return db.Applications.Where(a => a.Id == appId && a.OrganizationId == orgId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastTelemetryAt, now), ct);
    }

    private async Task<T?> ReadAsync<T>(MessageParser<T> parser, CancellationToken ct) where T : class, IMessage<T>
    {
        // Only OTLP/HTTP protobuf is supported. (Gzip is undone by the request-decompression middleware.)
        if (!(Request.ContentType?.StartsWith("application/x-protobuf", StringComparison.OrdinalIgnoreCase) ?? false)) return null;
        try
        {
            using var ms = new MemoryStream();
            var buffer = new byte[81_920];
            int n;
            while ((n = await Request.Body.ReadAsync(buffer, ct)) > 0)
            {
                ms.Write(buffer, 0, n);
                if (ms.Length > MaxDecompressedBytes) return null; // decompression-bomb guard
            }
            return parser.ParseFrom(ms.ToArray());
        }
        catch (InvalidProtocolBufferException) { return null; }
    }

    private IActionResult BadOtlp() => Problem(
        title: "Send OTLP/HTTP with Content-Type: application/x-protobuf (JSON is not supported).",
        statusCode: StatusCodes.Status415UnsupportedMediaType);

    private FileContentResult Proto(IMessage message) => File(message.ToByteArray(), "application/x-protobuf");
}
