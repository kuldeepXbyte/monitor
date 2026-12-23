using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using dSecure.API.Ai;
using dSecure.API.Alerting;
using dSecure.API.Contracts;
using dSecure.API.Controllers;
using dSecure.API.Monitoring;
using dSecure.API.Vulnerabilities;
using dSecure.Domain;
using dSecure.Infrastructure;
using Xunit;

namespace dSecure.IntegrationTests;

public sealed class WorkspaceTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    /// <summary>Answers the vulnerability database and records what would have gone to the AI provider.</summary>
    private sealed class Fakes : HttpMessageHandler, IAssistantModel
    {
        public readonly List<string> Prompts = [];

        public Task<string> AnswerAsync(string instructions, string input, CancellationToken ct)
        {
            Prompts.Add(input);
            return Task.FromResult("answer");
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            var json = request.RequestUri!.AbsolutePath.EndsWith("querybatch")
                ? body.Contains("4.17.15") ? """{"results":[{"vulns":[{"id":"GHSA-test"}]}]}""" : """{"results":[{}]}"""
                : """{"summary":"Prototype pollution","aliases":["CVE-2020-0001"],"database_specific":{"severity":"HIGH"}}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }
    }

    private (WebApplicationFactory<Program> App, Fakes Fakes) WithFakes()
    {
        var fakes = new Fakes();
        var app = factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Ai:ApiKey", "test-key");
            b.ConfigureTestServices(s =>
            {
                s.AddSingleton<IAssistantModel>(fakes);
                s.AddHttpClient(DependencyScanner.ClientName).ConfigurePrimaryHttpMessageHandler(() => fakes);
            });
        });
        return (app, fakes);
    }

    private static HttpClient As(WebApplicationFactory<Program> app, Tenant t)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = t.Client.DefaultRequestHeaders.Authorization;
        return client;
    }

    [Fact]
    public async Task Monitors_never_reach_private_addresses()
    {
        var a = await factory.RegisterTenantAsync("A");
        foreach (var target in new[] { "http://127.0.0.1/", "http://localhost/", "http://169.254.169.254/latest" })
        {
            var res = await a.Client.PostAsJsonAsync("/api/monitors", new MonitorRequest("x", MonitorType.Http, target, 60, null, null, 1, true), ApiFactory.Json);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        // The early refusal is only a courtesy: the check itself must refuse, e.g. for a name that later resolves inwards.
        foreach (var (type, target) in new[] { (MonitorType.Http, "http://localhost/"), (MonitorType.Tcp, "localhost:5432"), (MonitorType.Dns, "localhost"), (MonitorType.Ping, "127.0.0.1") })
        {
            var outcome = await MonitorChecker.CheckAsync(new UptimeMonitor { Type = type, Target = target }, allowPrivate: false, CancellationToken.None);
            Assert.False(outcome.Up);
            Assert.Contains("public address", outcome.Error);
            Assert.Null(outcome.DnsAnswer);
        }
    }

    [Fact]
    public async Task Findings_belong_to_one_organization_and_resolve_when_the_package_is_upgraded()
    {
        var (app, _) = WithFakes();
        var a = await factory.RegisterTenantAsync("A");
        var b = await factory.RegisterTenantAsync("B");
        var appId = (await a.CreateAppAsync()).Id;
        static string Lock(string version) => $$"""{"packages":{"node_modules/lodash":{"version":"{{version}}"} } }""";
        Task<HttpResponseMessage> Upload(Tenant t, string version) =>
            As(app, t).PostAsJsonAsync("/api/vulnerabilities/manifests", new ManifestUpload(appId, "package-lock.json", Lock(version)), ApiFactory.Json);
        async Task<List<FindingDto>> Findings(Tenant t) =>
            (await As(app, t).GetFromJsonAsync<FindingPage>("/api/vulnerabilities/findings", ApiFactory.Json))!.Items;

        Assert.Equal(HttpStatusCode.NotFound, (await Upload(b, "4.17.15")).StatusCode); // another organization's application
        (await Upload(a, "4.17.15")).EnsureSuccessStatusCode();
        var finding = Assert.Single(await Findings(a));
        Assert.Equal((SecuritySeverity.High, FindingStatus.Open), (finding.Severity, finding.Status));
        Assert.Empty(await Findings(b));
        var ignore = new FindingStatusRequest(FindingStatus.Ignored);
        Assert.Equal(HttpStatusCode.NotFound, (await As(app, b).PostAsJsonAsync($"/api/vulnerabilities/findings/{finding.Id}/status", ignore, ApiFactory.Json)).StatusCode);

        (await Upload(a, "4.17.21")).EnsureSuccessStatusCode();
        Assert.Equal(FindingStatus.Resolved, Assert.Single(await Findings(a)).Status);
    }

    [Fact]
    public async Task Data_reaches_the_assistant_only_after_opt_in_and_only_the_callers_own()
    {
        var (app, fakes) = WithFakes();
        var a = await factory.RegisterTenantAsync("A");
        var b = await factory.RegisterTenantAsync("B");
        foreach (var (tenant, marker) in new[] { (a, "marker-of-a"), (b, "marker-of-b") })
        {
            var key = (await tenant.CreateKeyAsync((await tenant.CreateAppAsync()).Id)).Secret;
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/ingest/logs") { Content = JsonContent.Create(new { logs = new[] { new { level = "error", message = marker } } }) };
            req.Headers.Add("X-API-Key", key);
            (await factory.CreateClient().SendAsync(req)).EnsureSuccessStatusCode();
        }

        var ask = new AskRequest("What is wrong?");
        Assert.Equal(HttpStatusCode.Conflict, (await As(app, a).PostAsJsonAsync("/api/ai/ask", ask, ApiFactory.Json)).StatusCode);
        Assert.Empty(fakes.Prompts);

        (await As(app, a).PutAsJsonAsync("/api/ai", new AiSettingRequest(true))).EnsureSuccessStatusCode();
        (await As(app, a).PostAsJsonAsync("/api/ai/ask", ask, ApiFactory.Json)).EnsureSuccessStatusCode();
        var prompt = Assert.Single(fakes.Prompts);
        Assert.Contains("marker-of-a", prompt);
        Assert.DoesNotContain("marker-of-b", prompt);
    }

    [Fact]
    public async Task Email_and_assignment_stay_inside_the_organization_and_escalation_is_sent_once()
    {
        var a = await factory.RegisterTenantAsync("A");
        var b = await factory.RegisterTenantAsync("B");

        var strangers = new CreateChannelRequest("mail", ChannelType.Email, b.Email);
        Assert.Equal(HttpStatusCode.BadRequest, (await a.Client.PostAsJsonAsync("/api/notification-channels", strangers, ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await a.Client.PostAsJsonAsync("/api/reports/schedules", new ScheduleRequest(ReportType.Usage, ReportFrequency.Daily, b.Email), ApiFactory.Json)).StatusCode);
        var channel = (await (await a.Client.PostAsJsonAsync("/api/notification-channels", new CreateChannelRequest("mail", ChannelType.Email, a.Email), ApiFactory.Json))
            .Content.ReadFromJsonAsync<ChannelDto>(ApiFactory.Json))!;

        // A rule that always fires, with escalation to the email channel.
        (await a.Client.PostAsJsonAsync("/api/alert-rules", new AlertRuleRequest
        {
            Name = "quiet", Signal = AlertSignal.LogCount, Comparison = AlertComparison.LessThan, Threshold = 1, WindowMinutes = 5,
            EscalateAfterMinutes = 5, EscalationChannelIds = [channel.Id],
        }, ApiFactory.Json)).EnsureSuccessStatusCode();
        await CycleAsync();

        var incident = Assert.Single((await a.Client.GetFromJsonAsync<PagedResult<IncidentDto>>("/api/incidents", ApiFactory.Json))!.Items);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await a.Client.PutAsJsonAsync($"/api/incidents/{incident.Id}/assignee", new AssignIncidentRequest(b.Auth.User.Id), ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await b.Client.PutAsJsonAsync($"/api/incidents/{incident.Id}/assignee", new AssignIncidentRequest(b.Auth.User.Id), ApiFactory.Json)).StatusCode);

        using (var scope = factory.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<AppDbContext>().Incidents.Where(i => i.Id == incident.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.StartedAt, DateTime.UtcNow.AddMinutes(-10)));
        await CycleAsync();
        await CycleAsync();

        using var check = factory.Services.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.EmailMessages.CountAsync(m => m.ToAddress == a.Email && m.Subject.Contains("Escalated")));
    }

    [Fact]
    public async Task Support_requests_are_private_to_their_organization()
    {
        var a = await factory.RegisterTenantAsync("A");
        var b = await factory.RegisterTenantAsync("B");
        var created = await (await a.Client.PostAsJsonAsync("/api/support/tickets", new NewTicketRequest("Help", TicketCategory.Problem, "secret detail"), ApiFactory.Json))
            .Content.ReadFromJsonAsync<TicketDetailDto>(ApiFactory.Json);
        var url = $"/api/support/tickets/{created!.Ticket.Id}";

        Assert.Empty((await b.Client.GetFromJsonAsync<List<TicketDto>>("/api/support/tickets", ApiFactory.Json))!);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsJsonAsync($"{url}/reply", new ReplyRequest("hi"), ApiFactory.Json)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.Client.GetAsync("/api/admin/tickets")).StatusCode);
    }

    private async Task CycleAsync()
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AlertEvaluator>().RunCycleAsync(CancellationToken.None);
    }
}
