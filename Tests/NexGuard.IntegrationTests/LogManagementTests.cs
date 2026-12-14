using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using NexGuard.API.Contracts;
using NexGuard.API.Controllers;
using NexGuard.API.Retention;
using NexGuard.Domain;
using Xunit;

namespace NexGuard.IntegrationTests;

public sealed class LogManagementTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static async Task Ingest(HttpClient anon, string key, params object[] logs)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ingest/logs") { Content = JsonContent.Create(new { logs }) };
        req.Headers.Add("X-API-Key", key);
        Assert.Equal(HttpStatusCode.Accepted, (await anon.SendAsync(req)).StatusCode);
    }

    private static string Id() => Guid.NewGuid().ToString("N");

    [Fact]
    public async Task Filters_analytics_and_export_work_on_the_same_logs()
    {
        var t = await factory.RegisterTenantAsync();
        var key = await t.CreateKeyAsync((await t.CreateAppAsync("Shop")).Id);
        var trace = Id();
        await Ingest(factory.CreateClient(), key.Secret,
            new { message = "order 17 failed", level = "error", service = "orders", host = "h1", traceId = trace },
            new { message = "order 99 failed", level = "error", service = "orders", host = "h1" },
            new { message = "=HYPERLINK(\"http://evil\"), \"quoted\"", level = "warn", service = "billing", host = "h2" },
            new { message = "started", level = "info", service = "orders", host = "h2" });

        T Get<T>(string path) => t.Client.GetFromJsonAsync<T>(path, ApiFactory.Json).GetAwaiter().GetResult()!;

        // filters: service, host, exact trace
        Assert.Equal(3, Get<PagedResult<LogDto>>("/api/logs?service=orders").Total);
        Assert.Equal(2, Get<PagedResult<LogDto>>("/api/logs?host=h2").Total);
        var byTrace = Get<PagedResult<LogDto>>($"/api/logs?traceId={trace}");
        Assert.Equal("order 17 failed", Assert.Single(byTrace.Items).Message);

        // facets feed the drop-downs
        var facets = Get<LogFacets>("/api/logs/facets");
        Assert.Equal(new[] { "billing", "orders" }, facets.Services);
        Assert.Equal(new[] { "h1", "h2" }, facets.Hosts);

        // analytics: level totals, noisiest service, and "order 17 failed" / "order 99 failed" are one pattern
        var from = Uri.EscapeDataString(DateTime.UtcNow.AddHours(-1).ToString("o"));
        var stats = Get<LogStatsDto>($"/api/logs/stats?from={from}");
        Assert.Equal(4, stats.Total);
        Assert.Equal(2, stats.Levels.Single(l => l.Level == LogSeverity.Error).Count);
        Assert.Equal(4, stats.Buckets.Sum(b => b.Levels.Sum(l => l.Count)));
        Assert.Equal("orders", stats.Services[0].Service);
        var pattern = stats.Patterns.Single(p => p.Pattern == "order # failed");
        Assert.Equal(2, pattern.Count);

        // export: CSV with a formula-injection guard and RFC 4180 quoting, NDJSON one object per line, both audited
        var csv = await t.Client.GetAsync("/api/logs/export?format=csv&service=billing");
        Assert.Equal("false", csv.Headers.GetValues("X-Export-Truncated").Single());
        var lines = (await csv.Content.ReadAsStringAsync()).TrimEnd().Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("timestamp,level,", lines[0]);
        Assert.Contains("\"'=HYPERLINK(\"\"http://evil\"\"), \"\"quoted\"\"\"", lines[1]);
        var nd = (await t.Client.GetStringAsync("/api/logs/export?format=ndjson&levels=Error")).TrimEnd().Split('\n');
        Assert.Equal(2, nd.Length);
        Assert.Equal(HttpStatusCode.BadRequest, (await t.Client.GetAsync("/api/logs/export?format=xml")).StatusCode);
        var audit = (await t.Client.GetFromJsonAsync<AuditPageDto>("/api/audit-logs?action=logs.exported", ApiFactory.Json))!;
        Assert.Equal(2, audit.Items.Count);
    }

    [Fact]
    public async Task Another_organization_sees_none_of_it()
    {
        var a = await factory.RegisterTenantAsync();
        var b = await factory.RegisterTenantAsync();
        var keyA = await a.CreateKeyAsync((await a.CreateAppAsync()).Id);
        var trace = Id();
        await Ingest(factory.CreateClient(), keyA.Secret, new { message = "secret-of-A", level = "error", service = "svc-a", traceId = trace });

        Assert.Empty((await b.Client.GetFromJsonAsync<LogFacets>("/api/logs/facets", ApiFactory.Json))!.Services);
        Assert.Equal(0, (await b.Client.GetFromJsonAsync<LogStatsDto>("/api/logs/stats", ApiFactory.Json))!.Total);
        Assert.Equal(0, (await b.Client.GetFromJsonAsync<PagedResult<LogDto>>($"/api/logs?traceId={trace}", ApiFactory.Json))!.Total);
        var export = await b.Client.GetStringAsync("/api/logs/export?format=ndjson");
        Assert.DoesNotContain("secret-of-A", export);
        // positive control
        Assert.Contains("secret-of-A", await a.Client.GetStringAsync("/api/logs/export?format=ndjson"));
    }

    [Fact]
    public async Task Retention_deletes_only_expired_logs_of_the_organization_it_applies_to()
    {
        var a = await factory.RegisterTenantAsync(); // default retention (30 days)
        var b = await factory.RegisterTenantAsync(); // chooses 7 days
        var keyA = await a.CreateKeyAsync((await a.CreateAppAsync()).Id);
        var keyB = await b.CreateKeyAsync((await b.CreateAppAsync()).Id);
        var anon = factory.CreateClient();
        object Log(string msg, int daysAgo) => new { message = msg, timestamp = DateTime.UtcNow.AddDays(-daysAgo) };
        await Ingest(anon, keyA.Secret, Log("a-40d", 40), Log("a-10d", 10), Log("a-now", 0));
        await Ingest(anon, keyB.Secret, Log("b-40d", 40), Log("b-10d", 10), Log("b-now", 0));

        Assert.Equal(HttpStatusCode.OK, (await b.Client.PutAsJsonAsync("/api/organization/log-retention", new LogRetentionRequest(7), ApiFactory.Json)).StatusCode);
        // limits: out of range is refused, and only administrators may change it
        Assert.Equal(HttpStatusCode.BadRequest, (await b.Client.PutAsJsonAsync("/api/organization/log-retention", new LogRetentionRequest(100_000), ApiFactory.Json)).StatusCode);
        var viewer = await b.JoinAsync(factory, OrgRole.Viewer);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PutAsJsonAsync("/api/organization/log-retention", new LogRetentionRequest(1), ApiFactory.Json)).StatusCode);

        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<RetentionProcessor>().RunCycleAsync(DateTime.UtcNow, CancellationToken.None);

        async Task<string[]> Messages(Tenant t) =>
            (await t.Client.GetFromJsonAsync<PagedResult<LogDto>>("/api/logs?pageSize=100", ApiFactory.Json))!.Items.Select(l => l.Message).Order().ToArray();
        Assert.Equal(new[] { "a-10d", "a-now" }, await Messages(a));
        Assert.Equal(new[] { "b-now" }, await Messages(b));

        var org = (await b.Client.GetFromJsonAsync<OrganizationDto>("/api/organization", ApiFactory.Json))!;
        Assert.Equal(7, org.LogRetentionDays);
        Assert.False(org.LogRetentionIsDefault);
    }
}
