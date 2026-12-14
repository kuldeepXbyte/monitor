using System.Net;
using System.Net.Http.Json;
using Google.Protobuf;
using NexGuard.API.Controllers;
using NexGuard.Domain;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Trace.V1;
using Xunit;
using static NexGuard.IntegrationTests.OtlpTests;

namespace NexGuard.IntegrationTests;

public sealed class ApmTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static KeyValue Attr(string k, string v) => new() { Key = k, Value = new AnyValue { StringValue = v } };

    /// <summary>
    /// web (server GET /orders/{id}) -> web client -> orders (server, fails with an exception) -> postgres;
    /// plus web -> api.stripe.com, a client call that has no callee spans.
    /// </summary>
    private static ExportTraceServiceRequest Checkout(string traceId, int orderNumber)
    {
        var t0 = DateTime.UtcNow.AddSeconds(-30);
        Span Make(string span, string? parent, string name, Span.Types.SpanKind kind, int startMs, int durMs, params KeyValue[] attrs)
        {
            var s = new Span
            {
                TraceId = Id(traceId), SpanId = Id(span), Name = name, Kind = kind,
                StartTimeUnixNano = Nanos(t0.AddMilliseconds(startMs)), EndTimeUnixNano = Nanos(t0.AddMilliseconds(startMs + durMs)),
            };
            if (parent is not null) s.ParentSpanId = Id(parent);
            s.Attributes.AddRange(attrs);
            return s;
        }

        var webRoot = Make("00000000000000a1", null, "GET /orders/{id}", Span.Types.SpanKind.Server, 0, 200, Attr("http.request.method", "GET"));
        var method = Make("00000000000000a4", "00000000000000a1", "OrderService.Place", Span.Types.SpanKind.Internal, 5, 50,
            Attr("code.namespace", "Shop.OrderService"), Attr("code.function", "Place"));
        var webCall = Make("00000000000000a2", "00000000000000a1", "HTTP GET", Span.Types.SpanKind.Client, 10, 120, Attr("server.address", "orders"));
        var stripe = Make("00000000000000a3", "00000000000000a1", "HTTP POST", Span.Types.SpanKind.Client, 135, 40,
            Attr("url.full", "https://api.stripe.com/v1/charges"));
        var ordersRoot = Make("00000000000000b1", "00000000000000a2", "GET /internal/orders", Span.Types.SpanKind.Server, 20, 100);
        ordersRoot.Status = new Status { Code = Status.Types.StatusCode.Error, Message = $"Order {orderNumber} not found" };
        var ev = new Span.Types.Event { Name = "exception", TimeUnixNano = Nanos(t0.AddMilliseconds(110)) };
        ev.Attributes.Add(Attr("exception.type", "System.InvalidOperationException"));
        ev.Attributes.Add(Attr("exception.message", $"Order {orderNumber} not found"));
        ev.Attributes.Add(Attr("exception.stacktrace", "at Orders.Find()"));
        ordersRoot.Events.Add(ev);
        var db = Make("00000000000000b2", "00000000000000b1", "SELECT orders", Span.Types.SpanKind.Client, 30, 60,
            Attr("db.system", "postgresql"), Attr("db.name", "shop"), Attr("db.statement", $"SELECT * FROM orders WHERE id = {orderNumber} AND tag = 'x{orderNumber}'"));

        return new ExportTraceServiceRequest
        {
            ResourceSpans =
            {
                new ResourceSpans { Resource = Res("web"), ScopeSpans = { new ScopeSpans { Spans = { webRoot, method, webCall, stripe } } } },
                new ResourceSpans { Resource = Res("orders"), ScopeSpans = { new ScopeSpans { Spans = { ordersRoot, db } } } },
            },
        };
    }

    [Fact]
    public async Task Apm_views_are_derived_from_traces()
    {
        var t = await factory.RegisterTenantAsync();
        var key = await t.CreateKeyAsync((await t.CreateAppAsync("Shop")).Id);
        var anon = factory.CreateClient();
        var traceIds = new[] { 123, 456 }.Select(_ => Guid.NewGuid().ToString("N")).ToArray();
        for (var i = 0; i < traceIds.Length; i++)
            Assert.Equal(HttpStatusCode.OK, (await Post(anon, "/v1/traces", Checkout(traceIds[i], 123 + i), key.Secret)).StatusCode);

        // Exceptions that arrive as logs are tracked too (numbers normalised), unless their trace already has the exception.
        var logReq = new HttpRequestMessage(HttpMethod.Post, "/api/ingest/logs")
        {
            Content = JsonContent.Create(new
            {
                logs = new object[]
                {
                    new { message = "charge failed", level = "error", service = "billing", exception = "System.TimeoutException: Gateway timed out after 30 s\n   at Billing.Charge()" },
                    new { message = "charge failed", level = "error", service = "billing", exception = "System.TimeoutException: Gateway timed out after 45 s\n   at Billing.Charge()" },
                    new { message = "dup", level = "error", service = "orders", traceId = traceIds[0], exception = "System.InvalidOperationException: Order 123 not found" },
                },
            }),
        };
        logReq.Headers.Add("X-API-Key", key.Secret);
        Assert.Equal(HttpStatusCode.Accepted, (await anon.SendAsync(logReq)).StatusCode);

        T Get<T>(string path) => t.Client.GetFromJsonAsync<T>(path, ApiFactory.Json).GetAwaiter().GetResult()!;

        // services: entry spans only (the client spans are not requests); orders failed both of its requests
        var services = Get<List<ServiceDto>>("/api/apm/services");
        var web = services.Single(s => s.Service == "web");
        var orders = services.Single(s => s.Service == "orders");
        Assert.Equal(2, web.Requests);
        Assert.Equal(0, web.Errors);
        Assert.InRange(web.P95Ms, 199, 201);
        Assert.Equal(2, orders.Requests);
        Assert.Equal(1.0, orders.ErrorRate);

        // requests
        var endpoint = Get<List<EndpointStats>>("/api/apm/endpoints?service=web").Single();
        Assert.Equal("GET /orders/{id}", endpoint.Name);
        Assert.Equal("GET", endpoint.Method);
        Assert.Equal(2, endpoint.Calls);

        // slow transactions: threshold applies
        Assert.Equal(2, Get<List<SlowTransaction>>("/api/apm/slow-transactions?service=web&minDurationMs=150").Count);
        Assert.Empty(Get<List<SlowTransaction>>("/api/apm/slow-transactions?service=web&minDurationMs=500"));

        // errors: two different order numbers are one problem; the failing span's exception wins over the status message
        var errors = Get<List<ErrorGroup>>("/api/apm/errors");
        Assert.Equal(2, errors.Count);
        var timeout = errors.Single(e => e.Service == "billing");
        Assert.Equal("System.TimeoutException", timeout.ExceptionType);
        Assert.Equal(2, timeout.Occurrences);
        Assert.Equal("log", timeout.Source);
        var error = errors.Single(e => e.Service == "orders"); // the duplicate log did not add an occurrence
        Assert.Equal("System.InvalidOperationException", error.ExceptionType);
        Assert.Equal("orders", error.Service);
        Assert.Equal(2, error.Occurrences);
        Assert.Equal(2, error.Traces);
        Assert.NotNull(error.SampleTraceId);
        Assert.Contains("Orders.Find", error.SampleStackTrace);

        // database: literals are normalised so both calls share one statement
        var stmt = Get<List<DatabaseStats>>("/api/apm/database").Single();
        Assert.Equal("postgresql", stmt.System);
        Assert.Equal("shop", stmt.Database);
        Assert.Equal("SELECT * FROM orders WHERE id = ? AND tag = ?", stmt.Statement);
        Assert.Equal(2, stmt.Calls);

        // external: stripe has no callee spans; the call to "orders" does, so it is not "external"
        var ext = Get<List<ExternalStats>>("/api/apm/external").Single();
        Assert.Equal("api.stripe.com", ext.Host);
        Assert.Equal(2, ext.Calls);

        // service map
        var map = Get<ServiceMap>("/api/apm/service-map");
        Assert.Contains(map.Edges, e => e.Source == "svc:web" && e.Target == "svc:orders" && e.Calls == 2);
        Assert.Contains(map.Edges, e => e.Source == "svc:orders" && e.Target == "db:postgresql / shop" && e.Calls == 2);
        Assert.Contains(map.Edges, e => e.Source == "svc:web" && e.Target == "ext:api.stripe.com" && e.Calls == 2);
        Assert.Equal(3, map.Edges.Count);
        Assert.Equal(ServiceMapNodeType.Database, map.Nodes.Single(n => n.Id == "db:postgresql / shop").Type);
        Assert.Equal(ServiceMapNodeType.External, map.Nodes.Single(n => n.Id == "ext:api.stripe.com").Type);

        // series and code insights
        Assert.NotEmpty(Get<ServiceSeriesDto>("/api/apm/series?service=web").Points);
        var code = Get<List<CodeStats>>("/api/apm/code").Single(); // internal span with code.* attributes; no children, so self time = duration
        Assert.Equal("Shop.OrderService.Place", code.Name);
        Assert.InRange(code.AvgSelfMs, 49, 51);
    }

    [Fact]
    public async Task Apm_data_never_crosses_organizations()
    {
        var a = await factory.RegisterTenantAsync();
        var b = await factory.RegisterTenantAsync();
        var keyA = await a.CreateKeyAsync((await a.CreateAppAsync()).Id);
        Assert.Equal(HttpStatusCode.OK, (await Post(factory.CreateClient(), "/v1/traces", Checkout(Guid.NewGuid().ToString("N"), 7), keyA.Secret)).StatusCode);

        foreach (var path in new[] { "services", "endpoints", "slow-transactions", "errors", "database", "external", "code" })
        {
            var body = await b.Client.GetStringAsync($"/api/apm/{path}");
            Assert.Equal("[]", body);
        }
        Assert.Empty((await b.Client.GetFromJsonAsync<ServiceMap>("/api/apm/service-map", ApiFactory.Json))!.Nodes);
        Assert.Empty((await b.Client.GetFromJsonAsync<ServiceSeriesDto>("/api/apm/series", ApiFactory.Json))!.Points);
        // positive control: the same calls do return data for the owner
        Assert.NotEqual("[]", await a.Client.GetStringAsync("/api/apm/services"));
        // anonymous callers are refused
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/apm/services")).StatusCode);
    }
}
