using System.Text.Json;
using Google.Protobuf;
using NexGuard.Domain;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Metrics.V1;

namespace NexGuard.API.Otlp;

/// <summary>Who the telemetry belongs to. Always derived from the API key, never from the payload.</summary>
public sealed record IngestContext(Guid OrganizationId, Guid ApplicationId, string? Environment);

/// <summary>Maps OTLP protobuf messages to NexGuard storage records. Pure functions, no I/O.</summary>
public static class OtlpMapper
{
    private const int MaxAttributes = 50;
    private const int MaxAttributeValueLength = 1000;

    // ---------------------------------------------------------------- logs
    public static List<LogEntry> ToLogs(ExportLogsServiceRequest req, IngestContext ctx)
    {
        var result = new List<LogEntry>();
        var now = DateTime.UtcNow;
        foreach (var rl in req.ResourceLogs)
        {
            var (service, host) = Resource(rl.Resource);
            foreach (var sl in rl.ScopeLogs)
            foreach (var r in sl.LogRecords)
            {
                var attrs = Attrs(r.Attributes);
                string? exception = null;
                if (attrs.Remove("exception.stacktrace", out var st)) exception = st;
                attrs.Remove("exception.type", out var exType);
                attrs.Remove("exception.message", out var exMsg);
                exception ??= exType is null && exMsg is null ? null : $"{exType}: {exMsg}";

                var ts = r.TimeUnixNano != 0 ? FromNanos(r.TimeUnixNano) : r.ObservedTimeUnixNano != 0 ? FromNanos(r.ObservedTimeUnixNano) : now;
                if (ts > now.AddMinutes(10)) ts = now;
                var message = AnyToString(r.Body);
                if (string.IsNullOrWhiteSpace(message)) message = r.SeverityText;
                if (string.IsNullOrWhiteSpace(message)) continue;

                result.Add(new LogEntry
                {
                    OrganizationId = ctx.OrganizationId,
                    ApplicationId = ctx.ApplicationId,
                    Timestamp = ts,
                    Level = Severity((int)r.SeverityNumber, r.SeverityText),
                    Message = Trunc(message!, 16_000)!,
                    Service = Line(service, 200),
                    Host = Line(host, 200),
                    Environment = ctx.Environment,
                    Exception = Trunc(exception, 32_000),
                    TraceId = NullIfEmpty(Hex(r.TraceId)),
                    SpanId = NullIfEmpty(Hex(r.SpanId)),
                    PropertiesJson = attrs.Count == 0 ? null : JsonSerializer.Serialize(attrs),
                });
            }
        }
        return result;
    }

    private static LogSeverity Severity(int n, string? text)
    {
        if (n >= 1) return n <= 4 ? LogSeverity.Trace : n <= 8 ? LogSeverity.Debug : n <= 12 ? LogSeverity.Information : n <= 16 ? LogSeverity.Warning : n <= 20 ? LogSeverity.Error : LogSeverity.Critical;
        return text?.ToLowerInvariant() switch
        {
            "trace" => LogSeverity.Trace, "debug" => LogSeverity.Debug, "warn" or "warning" => LogSeverity.Warning,
            "error" => LogSeverity.Error, "fatal" or "critical" => LogSeverity.Critical, _ => LogSeverity.Information,
        };
    }

    // ---------------------------------------------------------------- traces
    public static List<SpanRecord> ToSpans(ExportTraceServiceRequest req, IngestContext ctx)
    {
        var result = new List<SpanRecord>();
        foreach (var rs in req.ResourceSpans)
        {
            var (service, _) = Resource(rs.Resource);
            foreach (var ss in rs.ScopeSpans)
            foreach (var s in ss.Spans)
            {
                var traceId = Hex(s.TraceId);
                var spanId = Hex(s.SpanId);
                if (traceId.Length != 32 || spanId.Length != 16) continue; // malformed ids are unusable

                var start = FromNanos(s.StartTimeUnixNano);
                var end = s.EndTimeUnixNano >= s.StartTimeUnixNano ? FromNanos(s.EndTimeUnixNano) : start;
                var events = s.Events.Take(50).Select(e => new
                {
                    name = Trunc(e.Name, 200),
                    time = FromNanos(e.TimeUnixNano),
                    attributes = Attrs(e.Attributes),
                }).ToList();

                result.Add(new SpanRecord
                {
                    OrganizationId = ctx.OrganizationId,
                    ApplicationId = ctx.ApplicationId,
                    TraceId = traceId,
                    SpanId = spanId,
                    ParentSpanId = NullIfEmpty(Hex(s.ParentSpanId)),
                    Name = Trunc(string.IsNullOrWhiteSpace(s.Name) ? "(unnamed)" : s.Name, 500)!,
                    Service = Line(service, 200),
                    Kind = (int)s.Kind,
                    StartTime = start,
                    EndTime = end,
                    DurationMs = (end - start).TotalMilliseconds,
                    StatusCode = (int)(s.Status?.Code ?? 0),
                    StatusMessage = Trunc(s.Status?.Message, 2000),
                    AttributesJson = s.Attributes.Count == 0 ? null : JsonSerializer.Serialize(Attrs(s.Attributes)),
                    EventsJson = events.Count == 0 ? null : JsonSerializer.Serialize(events),
                });
            }
        }
        return result;
    }

    // ---------------------------------------------------------------- metrics
    public static List<MetricPoint> ToMetricPoints(ExportMetricsServiceRequest req, IngestContext ctx, int maxPoints = 20_000)
    {
        var result = new List<MetricPoint>();
        foreach (var rm in req.ResourceMetrics)
        {
            var (service, _) = Resource(rm.Resource);
            foreach (var sm in rm.ScopeMetrics)
            foreach (var m in sm.Metrics)
            {
                MetricPoint Make(string type, ulong nanos, double value, long? count, IEnumerable<KeyValue> attrs) => new()
                {
                    OrganizationId = ctx.OrganizationId,
                    ApplicationId = ctx.ApplicationId,
                    Name = Trunc(m.Name, 300)!,
                    Type = type,
                    Unit = Trunc(m.Unit, 50),
                    Service = Line(service, 200),
                    Timestamp = FromNanos(nanos),
                    Value = double.IsFinite(value) ? value : 0,
                    Count = count,
                    AttributesJson = JsonOrNull(Attrs(attrs)),
                };
                static double Num(NumberDataPoint p) => p.ValueCase == NumberDataPoint.ValueOneofCase.AsInt ? p.AsInt : p.AsDouble;

                switch (m.DataCase)
                {
                    case Metric.DataOneofCase.Gauge:
                        result.AddRange(m.Gauge.DataPoints.Select(p => Make("Gauge", p.TimeUnixNano, Num(p), null, p.Attributes)));
                        break;
                    case Metric.DataOneofCase.Sum:
                        var type = m.Sum.IsMonotonic ? "Counter" : "Gauge";
                        result.AddRange(m.Sum.DataPoints.Select(p => Make(type, p.TimeUnixNano, Num(p), null, p.Attributes)));
                        break;
                    case Metric.DataOneofCase.Histogram:
                        result.AddRange(m.Histogram.DataPoints.Select(p => Make("Histogram", p.TimeUnixNano, p.Count == 0 ? 0 : p.Sum / p.Count, (long)p.Count, p.Attributes)));
                        break;
                    case Metric.DataOneofCase.ExponentialHistogram:
                        result.AddRange(m.ExponentialHistogram.DataPoints.Select(p => Make("Histogram", p.TimeUnixNano, p.Count == 0 ? 0 : p.Sum / p.Count, (long)p.Count, p.Attributes)));
                        break;
                    case Metric.DataOneofCase.Summary:
                        result.AddRange(m.Summary.DataPoints.Select(p => Make("Histogram", p.TimeUnixNano, p.Count == 0 ? 0 : p.Sum / p.Count, (long)p.Count, p.Attributes)));
                        break;
                }
                if (result.Count >= maxPoints) return result.Take(maxPoints).ToList();
            }
        }
        return result;
    }

    // ---------------------------------------------------------------- helpers
    private static (string? Service, string? Host) Resource(OpenTelemetry.Proto.Resource.V1.Resource? r)
    {
        string? Find(string key) => r?.Attributes.FirstOrDefault(a => a.Key == key) is { } kv ? AnyToString(kv.Value) : null;
        return (Find("service.name"), Find("host.name") ?? Find("service.instance.id"));
    }

    private static Dictionary<string, string?> Attrs(IEnumerable<KeyValue> kvs)
    {
        var d = new Dictionary<string, string?>();
        foreach (var kv in kvs)
        {
            if (d.Count >= MaxAttributes) break;
            d[Trunc(kv.Key, 100)!] = Trunc(AnyToString(kv.Value), MaxAttributeValueLength);
        }
        return d;
    }

    private static string? JsonOrNull(Dictionary<string, string?> d) => d.Count == 0 ? null : JsonSerializer.Serialize(d);

    private static string? AnyToString(AnyValue? v) => v?.ValueCase switch
    {
        AnyValue.ValueOneofCase.StringValue => v.StringValue,
        AnyValue.ValueOneofCase.BoolValue => v.BoolValue ? "true" : "false",
        AnyValue.ValueOneofCase.IntValue => v.IntValue.ToString(),
        AnyValue.ValueOneofCase.DoubleValue => v.DoubleValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
        AnyValue.ValueOneofCase.BytesValue => Convert.ToHexString(v.BytesValue.Span).ToLowerInvariant(),
        null or AnyValue.ValueOneofCase.None => null,
        _ => v.ToString(), // arrays / key-value lists: protobuf JSON rendering
    };

    private static DateTime FromNanos(ulong nanos) => DateTime.UnixEpoch.AddTicks((long)(nanos / 100));
    private static string Hex(ByteString b) => Convert.ToHexString(b.Span).ToLowerInvariant();
    private static string? NullIfEmpty(string s) => s.Length == 0 || s.All(c => c == '0') ? null : s;
    private static string? Trunc(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
    private static string? Line(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : Trunc(string.Concat(s.Where(c => !char.IsControl(c))).Trim(), max);
}
