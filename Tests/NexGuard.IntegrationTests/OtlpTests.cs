using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Google.Protobuf;
using NexGuard.API.Contracts;
using NexGuard.API.Controllers;
using NexGuard.Domain;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Metrics.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Logs.V1;
using OpenTelemetry.Proto.Metrics.V1;
using OpenTelemetry.Proto.Resource.V1;
using OpenTelemetry.Proto.Trace.V1;
using Xunit;

namespace NexGuard.IntegrationTests;

public sealed class OtlpTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    internal static ByteString Id(string hex) => ByteString.CopyFrom(Convert.FromHexString(hex));
    internal static ulong Nanos(DateTime t) => (ulong)((t - DateTime.UnixEpoch).Ticks * 100);
    internal static Resource Res(string service) =>
        new() { Attributes = { new KeyValue { Key = "service.name", Value = new AnyValue { StringValue = service } } } };

    internal static async Task<HttpResponseMessage> Post(HttpClient c, string path, IMessage body, string? key, bool gzip = false)
    {
        var bytes = body.ToByteArray();
        if (gzip)
        {
            using var ms = new MemoryStream();
            await using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true)) await gz.WriteAsync(bytes);
            bytes = ms.ToArray();
        }
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(bytes) };
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        if (gzip) req.Content.Headers.ContentEncoding.Add("gzip");
        if (key is not null) req.Headers.Add("X-API-Key", key);
        return await c.SendAsync(req);
    }

    private static ExportTraceServiceRequest TwoSpanTrace(string traceId, string service)
    {
        var start = DateTime.UtcNow.AddSeconds(-2);
        var root = new Span
        {
            TraceId = Id(traceId), SpanId = Id("00000000000000a1"), Name = "GET /orders", Kind = Span.Types.SpanKind.Server,
            StartTimeUnixNano = Nanos(start), EndTimeUnixNano = Nanos(start.AddMilliseconds(120)),
            Status = new Status { Code = Status.Types.StatusCode.Error, Message = "boom" },
        };
        var child = new Span
        {
            TraceId = Id(traceId), SpanId = Id("00000000000000b2"), ParentSpanId = Id("00000000000000a1"), Name = "SELECT orders",
            Kind = Span.Types.SpanKind.Client, StartTimeUnixNano = Nanos(start.AddMilliseconds(10)), EndTimeUnixNano = Nanos(start.AddMilliseconds(90)),
        };
        child.Attributes.Add(new KeyValue { Key = "db.system", Value = new AnyValue { StringValue = "postgresql" } });
        root.Events.Add(new Span.Types.Event { Name = "exception", TimeUnixNano = Nanos(start.AddMilliseconds(100)) });
        var scope = new ScopeSpans { Spans = { root, child } };
        return new ExportTraceServiceRequest { ResourceSpans = { new ResourceSpans { Resource = Res(service), ScopeSpans = { scope } } } };
    }

    [Fact]
    public async Task Traces_are_ingested_over_otlp_and_retrievable_as_a_span_tree()
    {
        var t = await factory.RegisterTenantAsync();
        var key = await t.CreateKeyAsync((await t.CreateAppAsync("Orders")).Id);
        var anon = factory.CreateClient();
        var traceId = Guid.NewGuid().ToString("N");

        // gzip like an OpenTelemetry Collector would
        var res = await Post(anon, "/v1/traces", TwoSpanTrace(traceId, "orders-svc"), key.Secret, gzip: true);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/x-protobuf", res.Content.Headers.ContentType?.MediaType);

        var list = await t.Client.GetFromJsonAsync<PagedDto<TraceSummary>>("/api/traces?service=orders-svc", ApiFactory.Json);
        var summary = Assert.Single(list!.Items);
        Assert.Equal(traceId, summary.TraceId);
        Assert.Equal("GET /orders", summary.RootName);
        Assert.Equal("orders-svc", summary.Service);
        Assert.Equal(2, summary.SpanCount);
        Assert.True(summary.HasError);
        Assert.InRange(summary.DurationMs, 119, 121);

        var detail = await t.Client.GetFromJsonAsync<TraceDetailDto>($"/api/traces/{traceId}", ApiFactory.Json);
        Assert.Equal(2, detail!.Spans.Count);
        var child = detail.Spans.Single(s => s.Name == "SELECT orders");
        Assert.Equal("00000000000000a1", child.ParentSpanId);
        Assert.Contains("postgresql", child.Attributes!.Value.GetRawText());

        // filters
        Assert.Empty((await t.Client.GetFromJsonAsync<PagedDto<TraceSummary>>("/api/traces?service=nope", ApiFactory.Json))!.Items);
        Assert.Single((await t.Client.GetFromJsonAsync<PagedDto<TraceSummary>>("/api/traces?errorsOnly=true", ApiFactory.Json))!.Items);
        Assert.Empty((await t.Client.GetFromJsonAsync<PagedDto<TraceSummary>>("/api/traces?minDurationMs=500", ApiFactory.Json))!.Items);
    }

    [Fact]
    public async Task Traces_and_metrics_are_isolated_between_organizations()
    {
        var a = await factory.RegisterTenantAsync();
        var b = await factory.RegisterTenantAsync();
        var keyA = await a.CreateKeyAsync((await a.CreateAppAsync()).Id);
        var traceId = Guid.NewGuid().ToString("N");
        var anon = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await Post(anon, "/v1/traces", TwoSpanTrace(traceId, "svc"), keyA.Secret)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Post(anon, "/v1/metrics", GaugeMetric("secret.metric", 5), keyA.Secret)).StatusCode);

        // B cannot find A's trace by id, in search, or by direct fetch; nor see A's metric names.
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"/api/traces/{traceId}")).StatusCode);
        Assert.Empty((await b.Client.GetFromJsonAsync<PagedDto<TraceSummary>>($"/api/traces?traceId={traceId}", ApiFactory.Json))!.Items);
        Assert.Empty((await b.Client.GetFromJsonAsync<List<MetricName>>("/api/metrics/names", ApiFactory.Json))!);
        Assert.Single((await a.Client.GetFromJsonAsync<List<MetricName>>("/api/metrics/names", ApiFactory.Json))!);
        // positive control
        Assert.Equal(HttpStatusCode.OK, (await a.Client.GetAsync($"/api/traces/{traceId}")).StatusCode);
    }

    private static ExportMetricsServiceRequest GaugeMetric(string name, double value, int count = 1)
    {
        var m = new Metric { Name = name, Unit = "1", Gauge = new Gauge() };
        for (var i = 0; i < count; i++)
            m.Gauge.DataPoints.Add(new NumberDataPoint { TimeUnixNano = Nanos(DateTime.UtcNow.AddSeconds(-i)), AsDouble = value + i });
        return new ExportMetricsServiceRequest
        {
            ResourceMetrics = { new ResourceMetrics { Resource = Res("svc"), ScopeMetrics = { new ScopeMetrics { Metrics = { m } } } } },
        };
    }

    [Fact]
    public async Task Metrics_are_stored_and_aggregated_by_time_bucket()
    {
        var t = await factory.RegisterTenantAsync();
        var key = await t.CreateKeyAsync((await t.CreateAppAsync()).Id);

        // histogram: 4 observations summing to 40 => stored mean 10
        var hist = new Metric { Name = "http.server.duration", Unit = "ms", Histogram = new Histogram() };
        hist.Histogram.DataPoints.Add(new HistogramDataPoint { TimeUnixNano = Nanos(DateTime.UtcNow), Count = 4, Sum = 40 });
        var histReq = new ExportMetricsServiceRequest { ResourceMetrics = { new ResourceMetrics { Resource = Res("svc"), ScopeMetrics = { new ScopeMetrics { Metrics = { hist } } } } } };

        var anon = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await Post(anon, "/v1/metrics", GaugeMetric("cpu.load", 10, count: 3), key.Secret)).StatusCode); // 10, 11, 12
        Assert.Equal(HttpStatusCode.OK, (await Post(anon, "/v1/metrics", histReq, key.Secret)).StatusCode);

        var names = (await t.Client.GetFromJsonAsync<List<MetricName>>("/api/metrics/names", ApiFactory.Json))!;
        Assert.Contains(names, n => n.Name == "cpu.load" && n.Type == "Gauge");
        Assert.Contains(names, n => n.Name == "http.server.duration" && n.Type == "Histogram");

        async Task<double> Query(string name, string agg) =>
            (await t.Client.GetFromJsonAsync<MetricSeriesDto>($"/api/metrics/query?name={name}&agg={agg}&bucketSeconds=3600", ApiFactory.Json))!.Points.Sum(p => p.Value);

        Assert.Equal(11, await Query("cpu.load", "Avg"), 3);
        Assert.Equal(12, await Query("cpu.load", "Max"), 3);
        Assert.Equal(10, await Query("cpu.load", "Min"), 3);
        Assert.Equal(3, await Query("cpu.load", "Count"), 3);
        Assert.Equal(10, await Query("http.server.duration", "Avg"), 3);
        Assert.Equal(HttpStatusCode.BadRequest, (await t.Client.GetAsync("/api/metrics/query?name=")).StatusCode);
    }

    [Fact]
    public async Task Otlp_logs_land_in_the_same_log_explorer_with_trace_correlation()
    {
        var t = await factory.RegisterTenantAsync();
        var key = await t.CreateKeyAsync((await t.CreateAppAsync()).Id);
        var rec = new LogRecord
        {
            TimeUnixNano = Nanos(DateTime.UtcNow), SeverityNumber = SeverityNumber.Error, SeverityText = "ERROR",
            Body = new AnyValue { StringValue = "otlp: checkout exploded" }, TraceId = Id("0af7651916cd43dd8448eb211c80319c"), SpanId = Id("b7ad6b7169203331"),
            Attributes =
            {
                new KeyValue { Key = "exception.stacktrace", Value = new AnyValue { StringValue = "System.Exception: boom\n  at X()" } },
                new KeyValue { Key = "order.id", Value = new AnyValue { IntValue = 42 } },
            },
        };
        var req = new ExportLogsServiceRequest { ResourceLogs = { new ResourceLogs { Resource = Res("checkout"), ScopeLogs = { new ScopeLogs { LogRecords = { rec } } } } } };

        Assert.Equal(HttpStatusCode.OK, (await Post(factory.CreateClient(), "/v1/logs", req, key.Secret)).StatusCode);

        var page = await t.Client.GetFromJsonAsync<PagedDto<LogDto>>("/api/logs?levels=Error&search=checkout", ApiFactory.Json);
        var log = Assert.Single(page!.Items);
        Assert.Equal("checkout", log.Service);
        Assert.Equal("0af7651916cd43dd8448eb211c80319c", log.TraceId);
        Assert.Contains("boom", log.Exception);
        Assert.Contains("42", log.Properties!.Value.GetRawText());
    }

    [Fact]
    public async Task Otlp_endpoints_reject_bad_credentials_and_unsupported_payloads()
    {
        var t = await factory.RegisterTenantAsync();
        var key = await t.CreateKeyAsync((await t.CreateAppAsync()).Id);
        var anon = factory.CreateClient();
        var empty = new ExportTraceServiceRequest();

        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(anon, "/v1/traces", empty, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Post(anon, "/v1/traces", empty, "nxm_wrong")).StatusCode);
        // a user JWT is not an ingestion credential
        var asJwt = new HttpRequestMessage(HttpMethod.Post, "/v1/traces") { Content = new ByteArrayContent([]) };
        asJwt.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        asJwt.Headers.Authorization = new AuthenticationHeaderValue("Bearer", t.Auth.AccessToken);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.SendAsync(asJwt)).StatusCode);

        // JSON is not supported; garbage protobuf is rejected without a 500
        var json = new HttpRequestMessage(HttpMethod.Post, "/v1/traces") { Content = JsonContent.Create(new { }) };
        json.Headers.Add("X-API-Key", key.Secret);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await anon.SendAsync(json)).StatusCode);
        var junk = new HttpRequestMessage(HttpMethod.Post, "/v1/traces") { Content = new ByteArrayContent([0xFF, 0xFF, 0xFF, 0xFF, 0x0F]) };
        junk.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        junk.Headers.Add("X-API-Key", key.Secret);
        Assert.True((int)(await anon.SendAsync(junk)).StatusCode is >= 400 and < 500);

        // a well-formed but empty request is fine
        Assert.Equal(HttpStatusCode.OK, (await Post(anon, "/v1/traces", empty, key.Secret)).StatusCode);
    }

    private sealed record PagedDto<T>(List<T> Items, long Total);
}
