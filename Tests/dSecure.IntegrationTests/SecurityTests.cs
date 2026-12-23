using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using dSecure.API.Alerting;
using dSecure.API.Contracts;
using dSecure.API.Controllers;
using dSecure.Domain;
using Xunit;

namespace dSecure.IntegrationTests;

public sealed class SecurityTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task IngestAsync(string key, params object[] logs)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ingest/logs") { Content = JsonContent.Create(new { logs }) };
        req.Headers.Add("X-API-Key", key);
        (await factory.CreateClient().SendAsync(req)).EnsureSuccessStatusCode();
    }

    private static async Task<IReadOnlyList<SecurityEventDto>> EventsAsync(Tenant t) =>
        (await t.Client.GetFromJsonAsync<PagedResult<SecurityEventDto>>("/api/security/events", ApiFactory.Json))!.Items;

    private static object FailedLogin(int i) => new { level = "warning", message = $"Failed password for user{i} from 203.0.113.7" };

    [Fact]
    public async Task Attacks_become_events_for_their_own_organization_only_with_secrets_masked()
    {
        var a = await factory.RegisterTenantAsync("A");
        var b = await factory.RegisterTenantAsync("B");
        var viewer = await a.JoinAsync(factory, OrgRole.Viewer);
        var key = (await a.CreateKeyAsync((await a.CreateAppAsync()).Id)).Secret;

        // Below the threshold, failed sign-ins are only counted; the count carries across batches.
        await IngestAsync(key, Enumerable.Range(0, 6).Select(FailedLogin).ToArray());
        Assert.Empty(await EventsAsync(a));
        await IngestAsync(key, Enumerable.Range(6, 5).Select(FailedLogin).ToArray());
        await IngestAsync(key, new { level = "error", message = "GET /items?id=1 UNION SELECT password FROM users password=hunter2secret" });

        var events = await EventsAsync(a);
        var brute = Assert.Single(events, e => e.Category == SecurityCategory.BruteForce);
        Assert.Equal((SecuritySeverity.High, 11, "203.0.113.7"), (brute.Severity, brute.Count, brute.SourceIp));
        var sqli = Assert.Single(events, e => e.Category == SecurityCategory.SqlInjection);
        Assert.DoesNotContain(events, e => e.Evidence!.Contains("hunter2secret"));

        Assert.Empty(await EventsAsync(b));
        var status = new SetSecurityStatusRequest(SecurityEventStatus.Dismissed);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsJsonAsync($"/api/security/events/{sqli.Id}/status", status, ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.PostAsJsonAsync($"/api/security/events/{sqli.Id}/status", status, ApiFactory.Json)).StatusCode);
        Assert.NotEmpty(await EventsAsync(viewer));
    }

    [Fact]
    public async Task A_listed_address_is_flagged_for_its_owner_and_raises_the_security_alert()
    {
        var a = await factory.RegisterTenantAsync("A");
        var b = await factory.RegisterTenantAsync("B");
        var keyA = (await a.CreateKeyAsync((await a.CreateAppAsync()).Id)).Secret;
        var keyB = (await b.CreateKeyAsync((await b.CreateAppAsync()).Id)).Secret;
        (await a.Client.PostAsJsonAsync("/api/security/indicators", new AddIndicatorRequest(IndicatorType.Ip, "198.51.100.0/24", null), ApiFactory.Json)).EnsureSuccessStatusCode();
        var rule = new AlertRuleRequest
        {
            Name = "Threats", Signal = AlertSignal.SecurityEvents, MetricName = "High", Comparison = AlertComparison.GreaterOrEqual,
            Threshold = 1, WindowMinutes = 5, Severity = AlertSeverity.Critical,
        };
        (await a.Client.PostAsJsonAsync("/api/alert-rules", rule, ApiFactory.Json)).EnsureSuccessStatusCode();
        (await b.Client.PostAsJsonAsync("/api/alert-rules", rule, ApiFactory.Json)).EnsureSuccessStatusCode();

        // The same request reaches both organizations; only A listed the address.
        var line = new { level = "info", message = "Failed login", properties = new { ClientIp = "198.51.100.20" } };
        await IngestAsync(keyA, line);
        await IngestAsync(keyB, line);
        Assert.Contains(await EventsAsync(a), e => e.Category == SecurityCategory.IpReputation);
        Assert.Empty(await EventsAsync(b));

        using var scope = factory.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<AlertEvaluator>().RunCycleAsync(CancellationToken.None));
        Assert.Equal(1, (await a.Client.GetFromJsonAsync<PagedResult<IncidentDto>>("/api/incidents", ApiFactory.Json))!.Total);
        Assert.Equal(0, (await b.Client.GetFromJsonAsync<PagedResult<IncidentDto>>("/api/incidents", ApiFactory.Json))!.Total);
    }
}
