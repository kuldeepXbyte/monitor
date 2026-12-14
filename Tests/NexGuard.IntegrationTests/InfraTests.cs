using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NexGuard.Agent;
using NexGuard.Agent.Collectors;
using NexGuard.API.Alerting;
using NexGuard.API.Contracts;
using NexGuard.API.Infra;
using NexGuard.API.Retention;
using NexGuard.Domain;
using NexGuard.Infrastructure;
using Xunit;

namespace NexGuard.IntegrationTests;

public sealed class InfraTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    /// <summary>A report built with the agent's own type, so the agent and the server cannot drift apart unnoticed.</summary>
    private static HostReport Report(string name = "web-01", double cpu = 12.5, DateTime? at = null, int interval = 30, IReadOnlyList<DiskInfo>? disks = null,
        IReadOnlyList<ContainerInfo>? containers = null) => new(
        new HostInfo(name, "Linux", "Ubuntu 24.04", "X64", 8, 16L << 30, "10.0.0.5", "1.0.0", interval),
        at ?? DateTime.UtcNow, cpu, 0.4, 8L << 30, 0, 0, 3600, 1000, 500, 120,
        disks ?? [new DiskInfo("/", "ext4", 100L << 30, 90L << 30)], [new NicInfo("eth0", 1000, 500, 0)],
        [new ProcessInfo(1, "init", 0.1, 10_000_000, null)], [new ServiceInfo("nginx", "Stopped", "inactive")],
        [new CheckInfo("db", "tcp", "db:5432", true, 3.2, null)], containers, containers is null ? null : "27.0");

    private static async Task<HttpResponseMessage> SendAsync(HttpClient anon, string key, string path, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: new JsonSerializerOptions(JsonSerializerDefaults.Web)) };
        req.Headers.Add("X-API-Key", key);
        return await anon.SendAsync(req);
    }

    private async Task<string> KeyAsync(Tenant t) => (await t.CreateKeyAsync((await t.CreateAppAsync()).Id)).Secret;

    private static async Task<InfraHostDto[]> HostsAsync(Tenant t) =>
        (await t.Client.GetFromJsonAsync<InfraHostDto[]>("/api/infra/hosts", ApiFactory.Json))!;

    [Fact]
    public async Task A_host_report_shows_up_for_its_own_organization_only_with_bad_numbers_clamped()
    {
        var a = await factory.RegisterTenantAsync();
        var b = await factory.RegisterTenantAsync();
        var anon = factory.CreateClient();
        var key = await KeyAsync(a);

        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(anon, key, "/api/ingest/infra", Report(cpu: 5000))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(anon, "nxm_wrong", "/api/ingest/infra", Report())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await a.Client.PostAsJsonAsync("/api/ingest/infra", Report())).StatusCode); // a user token is not an API key

        var host = Assert.Single(await HostsAsync(a));
        Assert.Equal("up", host.Status);
        Assert.Equal(100, host.CpuPercent); // 5000 % is clamped, not stored
        Assert.Equal(90, host.DiskMaxPercent, 1);
        Assert.Equal(1, host.ServicesStopped);

        // A newer report updates the same host; an older one (agent catching up after an outage) must not overwrite the latest reading.
        await SendAsync(anon, key, "/api/ingest/infra", Report(cpu: 20));
        await SendAsync(anon, key, "/api/ingest/infra", Report(cpu: 77, at: DateTime.UtcNow.AddHours(-1)));
        Assert.Equal(20, Assert.Single(await HostsAsync(a)).CpuPercent);

        // Organization B sees nothing and cannot reach A's host by id (404, not 403).
        Assert.Empty(await HostsAsync(b));
        Assert.Equal(0, (await b.Client.GetFromJsonAsync<InfraOverviewDto>("/api/infra/overview", ApiFactory.Json))!.Hosts);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"/api/infra/hosts/{host.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"/api/infra/hosts/{host.Id}/series")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.DeleteAsync($"/api/infra/hosts/{host.Id}")).StatusCode);
        Assert.Single(await HostsAsync(a));

        var series = (await a.Client.GetFromJsonAsync<InfraSeriesDto>($"/api/infra/hosts/{host.Id}/series?from={Uri.EscapeDataString(DateTime.UtcNow.AddHours(-2).ToString("o"))}", ApiFactory.Json))!;
        Assert.Equal(3, series.Points.Sum(p => p.Samples));

        var viewer = await a.JoinAsync(factory, OrgRole.Viewer);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.Client.DeleteAsync($"/api/infra/hosts/{host.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await a.Client.DeleteAsync($"/api/infra/hosts/{host.Id}")).StatusCode);
        Assert.Empty(await HostsAsync(a));
    }

    [Fact]
    public async Task A_host_that_stops_reporting_is_down_and_the_alert_rules_notice_and_recover()
    {
        var t = await factory.RegisterTenantAsync();
        var anon = factory.CreateClient();
        var key = await KeyAsync(t);
        await SendAsync(anon, key, "/api/ingest/infra", Report("db-01", cpu: 95));

        async Task<AlertRuleDto> NewRule(AlertRuleRequest r)
        {
            var res = await t.Client.PostAsJsonAsync("/api/alert-rules", r);
            res.EnsureSuccessStatusCode();
            return (await res.Content.ReadFromJsonAsync<AlertRuleDto>(ApiFactory.Json))!;
        }
        async Task<AlertRuleDto> Current(Guid id) =>
            (await t.Client.GetFromJsonAsync<AlertRuleDto[]>("/api/alert-rules", ApiFactory.Json))!.Single(r => r.Id == id);
        async Task Cycle()
        {
            using var scope = factory.Services.CreateScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<AlertEvaluator>().RunCycleAsync(CancellationToken.None));
        }

        // validation: only known host metrics
        var bad = await t.Client.PostAsJsonAsync("/api/alert-rules", new AlertRuleRequest { Name = "x", Signal = AlertSignal.HostMetric, MetricName = "gpu", Threshold = 1 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var cpuRule = await NewRule(new AlertRuleRequest { Name = "CPU", Signal = AlertSignal.HostMetric, MetricName = "cpu", Aggregation = MetricAggregation.Max, Threshold = 90, WindowMinutes = 5 });
        var downRule = await NewRule(new AlertRuleRequest { Name = "Silent", Signal = AlertSignal.HostsDown, Threshold = 0, WindowMinutes = 5 });
        await Cycle();
        Assert.Equal(AlertState.Firing, (await Current(cpuRule.Id)).State);
        Assert.Equal(AlertState.Ok, (await Current(downRule.Id)).State);
        Assert.Equal(0, (await Current(downRule.Id)).LastValue);

        // The host goes quiet for 20 minutes.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.InfraHosts.Where(h => h.OrganizationId == t.OrgId).ExecuteUpdateAsync(s => s
                .SetProperty(h => h.LastSeenAt, DateTime.UtcNow.AddMinutes(-20)).SetProperty(h => h.FirstSeenAt, DateTime.UtcNow.AddHours(-2)));
        }
        Assert.Equal("down", Assert.Single(await HostsAsync(t)).Status);
        var overview = (await t.Client.GetFromJsonAsync<InfraOverviewDto>("/api/infra/overview", ApiFactory.Json))!;
        Assert.Equal((1, 0, 1), (overview.Hosts, overview.HostsUp, overview.HostsDown));
        Assert.Equal("db-01", Assert.Single(overview.DownHosts).Name);
        await Cycle();
        Assert.Equal(AlertState.Firing, (await Current(downRule.Id)).State);

        // It comes back.
        await SendAsync(anon, key, "/api/ingest/infra", Report("db-01", cpu: 10));
        Assert.Equal("up", Assert.Single(await HostsAsync(t)).Status);
        await Cycle();
        Assert.Equal(AlertState.Ok, (await Current(downRule.Id)).State);
    }

    [Fact]
    public async Task Containers_and_kubernetes_are_reported_and_isolated_per_organization()
    {
        var a = await factory.RegisterTenantAsync();
        var b = await factory.RegisterTenantAsync();
        var anon = factory.CreateClient();
        var key = await KeyAsync(a);

        ContainerInfo C(string n, string state) => new("abc123", n, "nginx:1.27", state, "Up", 3.5, 50_000_000, 100_000_000, 10, 5, 2);
        await SendAsync(anon, key, "/api/ingest/infra", Report(containers: [C("web", "running"), C("old", "exited")]));
        var containers = (await a.Client.GetFromJsonAsync<InfraContainerDto[]>("/api/infra/containers", ApiFactory.Json))!;
        Assert.Equal(["old", "web"], containers.Select(c => c.Container.Name).ToArray()); // not-running first: problems on top
        Assert.Equal(1, (await a.Client.GetFromJsonAsync<InfraOverviewDto>("/api/infra/overview", ApiFactory.Json))!.ContainersRunning);
        Assert.Empty((await b.Client.GetFromJsonAsync<InfraContainerDto[]>("/api/infra/containers", ApiFactory.Json))!);

        var cluster = new ClusterReport("prod", "v1.31.0", 60,
            [new K8sNode("n1", true, "control-plane", "v1.31.0", 4, 8L << 30, 1.2, 3L << 30, 2, 110, null), new K8sNode("n2", false, null, "v1.31.0", 4, 8L << 30, null, null, 0, 110, "MemoryPressure")],
            [new K8sPod("shop", "api-1", "n1", "Running", 1, 1, 0, "Deployment", "api", 0.1, 1000, null),
             new K8sPod("shop", "api-2", "n1", "Running", 0, 1, 14, "Deployment", "api", null, null, "CrashLoopBackOff"),
             new K8sPod("shop", "job-1", "n1", "Succeeded", 0, 1, 0, "Job", "job", null, null, null)],
            [new K8sWorkload("shop", "Deployment", "api", 2, 1)]);
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(anon, key, "/api/ingest/kubernetes", cluster)).StatusCode);

        var list = (await a.Client.GetFromJsonAsync<KubernetesClusterDto[]>("/api/infra/kubernetes/clusters", ApiFactory.Json))!;
        var c0 = Assert.Single(list);
        Assert.Equal(("prod", "up", 2, 1, 3, 1, 1), (c0.Name, c0.Status, c0.NodeCount, c0.NodesReady, c0.PodCount, c0.PodsUnhealthy, c0.WorkloadsDegraded)); // a completed job is healthy
        var detail = (await a.Client.GetFromJsonAsync<KubernetesClusterDetailDto>($"/api/infra/kubernetes/clusters/{c0.Id}", ApiFactory.Json))!;
        Assert.Equal("CrashLoopBackOff", detail.Snapshot!.Pods.Single(p => p.Name == "api-2").Reason);

        Assert.Empty((await b.Client.GetFromJsonAsync<KubernetesClusterDto[]>("/api/infra/kubernetes/clusters", ApiFactory.Json))!);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"/api/infra/kubernetes/clusters/{c0.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.DeleteAsync($"/api/infra/kubernetes/clusters/{c0.Id}")).StatusCode);
    }

    [Fact]
    public async Task Retention_prunes_old_host_readings_but_keeps_recent_ones()
    {
        var t = await factory.RegisterTenantAsync();
        await SendAsync(factory.CreateClient(), await KeyAsync(t), "/api/ingest/infra", Report("old-01"));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var host = await db.InfraHosts.SingleAsync(h => h.OrganizationId == t.OrgId);
        db.InfraSamples.Add(new InfraSample { HostId = host.Id, OrganizationId = t.OrgId, Timestamp = DateTime.UtcNow.AddDays(-90), CpuPercent = 1 });
        await db.SaveChangesAsync();

        await scope.ServiceProvider.GetRequiredService<RetentionProcessor>().RunCycleAsync(DateTime.UtcNow, CancellationToken.None);

        var left = await db.InfraSamples.AsNoTracking().Where(s => s.HostId == host.Id).Select(s => s.Timestamp).ToListAsync();
        Assert.Single(left);
        Assert.True(left[0] > DateTime.UtcNow.AddDays(-1));
    }
}

/// <summary>The agent's parsers, which run on machines this suite cannot reach (Linux /proc, Kubernetes, Docker).</summary>
public sealed class AgentParserTests
{
    [Fact]
    public void Kubernetes_quantities_proc_files_and_docker_stats_are_read_correctly()
    {
        Assert.Equal(0.25, Parsers.Quantity("250m"));
        Assert.Equal(1.5, Parsers.Quantity("1500000u"));
        Assert.Equal(0.0015, Parsers.Quantity("1500000n")!.Value, 6);
        Assert.Equal(129d * 1024 * 1024, Parsers.Quantity("129Mi"));
        Assert.Equal(2e9, Parsers.Quantity("2G"));
        Assert.Equal(4, Parsers.Quantity("4"));
        Assert.Null(Parsers.Quantity("lots"));

        var (busy, total) = Parsers.ParseProcStatCpu("cpu  100 0 50 800 50 0 0 0 0 0\ncpu0 1 1 1 1 1 0 0 0 0 0\n")!.Value;
        Assert.Equal((150, 1000), (busy, total)); // idle + iowait are not busy

        var mem = Parsers.ParseMeminfo("MemTotal:       16000000 kB\nMemFree: 1000 kB\nMemAvailable:    4000000 kB\nSwapTotal: 2000000 kB\nSwapFree: 1500000 kB\n");
        Assert.Equal((16_000_000L * 1024, 12_000_000L * 1024, 2_000_000L * 1024, 500_000L * 1024), mem);

        using var doc = JsonDocument.Parse("""
            {"cpu_stats":{"cpu_usage":{"total_usage":300},"system_cpu_usage":2000,"online_cpus":4},
             "precpu_stats":{"cpu_usage":{"total_usage":100},"system_cpu_usage":1000},
             "memory_stats":{"usage":1000,"limit":5000,"stats":{"inactive_file":200}},
             "networks":{"eth0":{"rx_bytes":10,"tx_bytes":20},"eth1":{"rx_bytes":1,"tx_bytes":2}}}
            """);
        Assert.Equal(80, DockerStats.CpuPercent(doc.RootElement), 3); // 200/1000 * 4 cpus * 100
        Assert.Equal((800L, 5000L), DockerStats.Memory(doc.RootElement));
        Assert.Equal((11L, 22L), DockerStats.Network(doc.RootElement));
    }
}
