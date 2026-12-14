using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NexGuard.API.Alerting;
using NexGuard.API.Contracts;
using NexGuard.Domain;
using NexGuard.Infrastructure;
using Xunit;

namespace NexGuard.IntegrationTests;

public sealed class AlertTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    /// <summary>A local HTTP server standing in for Slack/Teams/a customer webhook. Counts and records hits per path.</summary>
    private sealed class Receiver : IAsyncDisposable
    {
        private readonly WebApplication _app;
        public ConcurrentDictionary<string, List<string>> Hits { get; } = new();
        public string BaseUrl { get; }

        public Receiver()
        {
            var b = WebApplication.CreateSlimBuilder();
            b.WebHost.UseSetting(WebHostDefaults.ServerUrlsKey, "http://127.0.0.1:0");
            _app = b.Build();
            _app.MapPost("/{name}", async (string name, HttpRequest r) =>
            {
                using var reader = new StreamReader(r.Body);
                Hits.GetOrAdd(name, _ => []).Add(await reader.ReadToEndAsync());
                return name == "fail" ? Results.StatusCode(500) : Results.Ok();
            });
            _app.StartAsync().GetAwaiter().GetResult();
            BaseUrl = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/');
        }

        public int Count(string path) => Hits.TryGetValue(path, out var l) ? l.Count : 0;
        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }

    private static async Task IngestErrors(HttpClient anon, string key, int n)
    {
        var logs = Enumerable.Range(0, n).Select(i => new { level = "error", message = $"payment failed {i}" }).ToArray();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/ingest/logs") { Content = JsonContent.Create(new { logs }) };
        req.Headers.Add("X-API-Key", key);
        (await anon.SendAsync(req)).EnsureSuccessStatusCode();
    }

    private async Task Cycle()
    {
        using var scope = factory.Services.CreateScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<AlertEvaluator>().RunCycleAsync(CancellationToken.None));
    }

    private static async Task<ChannelDto> NewChannel(Tenant t, string url, string name = "ch", ChannelType type = ChannelType.Webhook)
    {
        var res = await t.Client.PostAsJsonAsync("/api/notification-channels", new CreateChannelRequest(name, type, url));
        res.EnsureSuccessStatusCode();
        return (await res.Content.ReadFromJsonAsync<ChannelDto>(ApiFactory.Json))!;
    }

    private static AlertRuleRequest LogRule(double threshold, params Guid[] channels) => new()
    {
        Name = "Payment errors", Signal = AlertSignal.LogCount, MinLogLevel = LogSeverity.Error,
        Comparison = AlertComparison.GreaterOrEqual, Threshold = threshold, WindowMinutes = 5, Severity = AlertSeverity.Critical,
        ChannelIds = [.. channels],
    };

    [Fact]
    public async Task A_rule_notifies_once_per_transition_only_counts_its_own_tenant_and_never_re_sends_to_a_channel_that_already_got_it()
    {
        await using var rx = new Receiver();
        var a = await factory.RegisterTenantAsync("A");
        var b = await factory.RegisterTenantAsync("B");
        var keyA = await a.CreateKeyAsync((await a.CreateAppAsync()).Id);
        var keyB = await b.CreateKeyAsync((await b.CreateAppAsync()).Id);
        var anon = factory.CreateClient();

        var ok = await NewChannel(a, $"{rx.BaseUrl}/ok", "ok");
        var bad = await NewChannel(a, $"{rx.BaseUrl}/fail", "bad"); // the destination answers 500
        var rule = (await (await a.Client.PostAsJsonAsync("/api/alert-rules", LogRule(3, ok.Id, bad.Id))).Content
            .ReadFromJsonAsync<AlertRuleDto>(ApiFactory.Json))!;

        // Tenant B has plenty of errors; tenant A has only 2, below the threshold of 3.
        await IngestErrors(anon, keyB.Secret, 10);
        await IngestErrors(anon, keyA.Secret, 2);
        await Cycle();
        Assert.Equal(AlertState.Ok, (await GetRule(a, rule.Id)).State);
        Assert.Equal(0, rx.Count("ok"));

        // Crossing the threshold fires once: both channels are tried, only "ok" succeeds.
        await IngestErrors(anon, keyA.Secret, 2);
        await Cycle();
        Assert.Equal(AlertState.Firing, (await GetRule(a, rule.Id)).State);
        Assert.Equal(1, rx.Count("ok"));
        Assert.Contains("alert.fired", rx.Hits["ok"][0]);
        Assert.Equal(1, rx.Count("fail"));

        // Still firing: no new event; the failed channel is retried up to the maximum, the good one is never re-sent.
        for (var i = 0; i < AlertEvaluator.MaxAttempts; i++) await Cycle();
        Assert.Equal(1, rx.Count("ok"));
        Assert.Equal(AlertEvaluator.MaxAttempts, rx.Count("fail"));
        var events = await GetEvents(a);
        var fired = Assert.Single(events, e => e.Kind == AlertEventKind.Fired);
        Assert.Equal(DeliveryStatus.Failed, fired.DeliveryStatus);
        Assert.Equal(1, (await GetIncidents(a)).Count(i => i.Status == IncidentStatus.Open));

        // Recovery sends one "resolved" and resolves the incident automatically.
        var update = LogRule(100, ok.Id); update.Name = rule.Name;
        (await a.Client.PutAsJsonAsync($"/api/alert-rules/{rule.Id}", update)).EnsureSuccessStatusCode();
        await Cycle();
        Assert.Equal(AlertState.Ok, (await GetRule(a, rule.Id)).State);
        Assert.Equal(2, rx.Count("ok"));
        Assert.Contains("alert.resolved", rx.Hits["ok"][1]);
        var incident = Assert.Single(await GetIncidents(a));
        Assert.Equal(IncidentStatus.Resolved, incident.Status);
        Assert.True(incident.AutoResolved);
        await Cycle();
        Assert.Equal(2, rx.Count("ok"));
    }

    [Fact]
    public async Task Channel_urls_are_secrets_never_returned_and_never_stored_in_plaintext()
    {
        await using var rx = new Receiver();
        var t = await factory.RegisterTenantAsync();
        var secretUrl = $"{rx.BaseUrl}/secret-token-9f3a";
        var created = await t.Client.PostAsJsonAsync("/api/notification-channels", new CreateChannelRequest("Ops", ChannelType.Slack, secretUrl));
        created.EnsureSuccessStatusCode();

        Assert.DoesNotContain("secret-token-9f3a", await created.Content.ReadAsStringAsync());
        Assert.DoesNotContain("secret-token-9f3a", await t.Client.GetStringAsync("/api/notification-channels"));
        using var scope = factory.Services.CreateScope();
        var stored = await scope.ServiceProvider.GetRequiredService<AppDbContext>().NotificationChannels.AsNoTracking().SingleAsync(c => c.OrganizationId == t.OrgId);
        Assert.DoesNotContain("secret-token-9f3a", stored.ProtectedUrl);
        // ...and it still round-trips: the test endpoint decrypts it and reaches the receiver.
        var test = await t.Client.PostAsync($"/api/notification-channels/{stored.Id}/test", null);
        Assert.True((await test.Content.ReadFromJsonAsync<ChannelTestResult>(ApiFactory.Json))!.Ok);
        Assert.Equal(1, rx.Count("secret-token-9f3a"));
    }

    [Fact]
    public async Task Other_tenants_cannot_touch_rules_channels_or_incidents_and_viewers_cannot_write()
    {
        var owner = await factory.RegisterTenantAsync("Owner");
        var other = await factory.RegisterTenantAsync("Other");
        var ch = await NewChannel(owner, "http://127.0.0.1:9/x");
        var rule = (await (await owner.Client.PostAsJsonAsync("/api/alert-rules", LogRule(1, ch.Id))).Content.ReadFromJsonAsync<AlertRuleDto>(ApiFactory.Json))!;
        Guid incidentId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var i = new Incident { OrganizationId = owner.OrgId, RuleId = rule.Id, Title = "x" };
            db.Incidents.Add(i); await db.SaveChangesAsync(); incidentId = i.Id;
        }

        // Another organization: everything is "not found", and lists are empty.
        var c = other.Client;
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/alert-rules/{rule.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PutAsJsonAsync($"/api/alert-rules/{rule.Id}", LogRule(5))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync($"/api/alert-rules/{rule.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.DeleteAsync($"/api/notification-channels/{ch.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync($"/api/notification-channels/{ch.Id}/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/incidents/{incidentId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync($"/api/incidents/{incidentId}/acknowledge", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PostAsync($"/api/incidents/{incidentId}/resolve", null)).StatusCode);
        Assert.Empty(await GetIncidents(other));
        Assert.Equal("[]", (await c.GetStringAsync("/api/alert-rules")).Trim());
        // A rule cannot reference another organization's channel or application.
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/alert-rules", LogRule(1, ch.Id))).StatusCode);
        var foreignApp = await owner.CreateAppAsync("OwnerApp");
        var withApp = LogRule(1); withApp.ApplicationId = foreignApp.Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync("/api/alert-rules", withApp)).StatusCode);

        // A viewer in the owner's organization can read but not write.
        var email = $"v{Guid.NewGuid():N}@example.com";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var u = new User { Email = email, DisplayName = "Viewer", PasswordHash = BCrypt.Net.BCrypt.HashPassword("Passw0rd!123"), EmailVerifiedAt = DateTime.UtcNow };
            db.Users.Add(u);
            db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = owner.OrgId, UserId = u.Id, Role = OrgRole.Viewer });
            await db.SaveChangesAsync();
        }
        var v = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        var auth = (await (await v.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, "Passw0rd!123"))).Content.ReadFromJsonAsync<AuthResponse>(ApiFactory.Json))!;
        v.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        Assert.Equal(HttpStatusCode.OK, (await v.GetAsync("/api/alert-rules")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await v.PostAsJsonAsync("/api/alert-rules", LogRule(1))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await v.PutAsJsonAsync($"/api/alert-rules/{rule.Id}", LogRule(9))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await v.DeleteAsync($"/api/alert-rules/{rule.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await v.PostAsJsonAsync("/api/notification-channels", new CreateChannelRequest("x", ChannelType.Webhook, "http://127.0.0.1:9/x"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await v.PostAsync($"/api/incidents/{incidentId}/acknowledge", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await v.PostAsync($"/api/incidents/{incidentId}/resolve", null)).StatusCode);
    }

    [Theory]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)] // cloud metadata
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("fd00::1", false)]
    [InlineData("::ffff:127.0.0.1", false)] // IPv4-mapped loopback
    [InlineData("8.8.8.8", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("2606:4700:4700::1111", true)]
    public void Only_public_addresses_are_allowed_webhook_targets(string address, bool expected) =>
        Assert.Equal(expected, OutboundPolicy.IsPublicAddress(IPAddress.Parse(address)));

    [Fact]
    public async Task The_webhook_client_refuses_to_connect_to_a_private_address_unless_explicitly_allowed()
    {
        await using var rx = new Receiver(); // listens on loopback
        using var blocked = new HttpClient(OutboundPolicy.CreateHandler(allowPrivate: false));
        await Assert.ThrowsAsync<HttpRequestException>(() => blocked.PostAsync($"{rx.BaseUrl}/ok", new StringContent("{}")));
        Assert.Equal(0, rx.Count("ok"));

        using var allowed = new HttpClient(OutboundPolicy.CreateHandler(allowPrivate: true));
        (await allowed.PostAsync($"{rx.BaseUrl}/ok", new StringContent("{}"))).EnsureSuccessStatusCode();
        Assert.Equal(1, rx.Count("ok"));
    }

    private static async Task<AlertRuleDto> GetRule(Tenant t, Guid id) =>
        (await t.Client.GetFromJsonAsync<AlertRuleDto>($"/api/alert-rules/{id}", ApiFactory.Json))!;

    private static async Task<List<AlertEventDto>> GetEvents(Tenant t) =>
        (await t.Client.GetFromJsonAsync<PagedResult<AlertEventDto>>("/api/alert-events", ApiFactory.Json))!.Items.ToList();

    private static async Task<List<IncidentDto>> GetIncidents(Tenant t) =>
        (await t.Client.GetFromJsonAsync<PagedResult<IncidentDto>>("/api/incidents", ApiFactory.Json))!.Items.ToList();
}
