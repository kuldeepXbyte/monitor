using System.Reflection;
using dSecure.Agent.Collectors;

namespace dSecure.Agent;

/// <summary>Reports the machine (and its Docker containers, service states and probes) every interval.</summary>
public sealed class HostWorker(
    AgentOptions options, HostCollector host, ServiceChecks checks, DockerCollector docker, Reporter reporter, ILogger<HostWorker> log) : BackgroundService
{
    private static readonly string Version = typeof(HostWorker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "1.0.0";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.HostMetrics.Enabled) { log.LogInformation("Host metrics are disabled (Agent:HostMetrics:Enabled=false)."); return; }
        log.LogInformation("Host monitoring started as {Host} ({Platform}), every {Seconds} s.", HostCollector.HostName(options), HostCollector.Platform, options.Interval.TotalSeconds);

        await host.CollectAsync(stoppingToken); // primes the CPU / network / process counters
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);

        using var timer = new PeriodicTimer(options.Interval);
        do
        {
            try { await ReportOnceAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Collecting host data failed; will retry next interval.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task ReportOnceAsync(CancellationToken ct)
    {
        var r = await host.CollectAsync(ct);
        var servicesTask = checks.ServicesAsync(ct);
        var checksTask = checks.ChecksAsync(ct);
        var dockerTask = docker.CollectAsync(ct);
        await Task.WhenAll(servicesTask, checksTask, dockerTask);
        var containers = dockerTask.Result;

        var report = new HostReport(
            new HostInfo(HostCollector.HostName(options), HostCollector.Platform, System.Runtime.InteropServices.RuntimeInformation.OSDescription,
                System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(), Environment.ProcessorCount, r.MemoryTotal, HostCollector.LocalIPv4(), Version,
                (int)options.Interval.TotalSeconds),
            DateTime.UtcNow, r.CpuPercent, r.Load1, r.MemoryUsed, r.SwapUsed, r.SwapTotal, r.UptimeSeconds, r.NetRx, r.NetTx, r.ProcessCount,
            r.Disks, r.Interfaces, r.TopProcesses, servicesTask.Result, checksTask.Result, containers?.Containers, containers?.Version,
            HostCollector.ListeningPorts(options));
        if (await reporter.SendHostAsync(report, ct)) log.LogDebug("Reported: CPU {Cpu:0.0}%, memory {Mem:0.0}%", r.CpuPercent, r.MemoryTotal == 0 ? 0 : 100.0 * r.MemoryUsed / r.MemoryTotal);
    }
}

/// <summary>Reports the Kubernetes cluster the agent runs in. Enable with <c>Agent:Kubernetes:Enabled</c>.</summary>
public sealed class KubernetesWorker(AgentOptions options, KubernetesCollector collector, Reporter reporter, ILogger<KubernetesWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Kubernetes.Enabled) return;
        var name = string.IsNullOrWhiteSpace(options.Kubernetes.ClusterName) ? "default" : options.Kubernetes.ClusterName.Trim();
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.Kubernetes.IntervalSeconds, 10, 3600));
        log.LogInformation("Kubernetes monitoring started for cluster {Cluster}, every {Seconds} s.", name, interval.TotalSeconds);

        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                if (await collector.CollectAsync(stoppingToken) is { } r)
                    await reporter.SendClusterAsync(new ClusterReport(name, r.Version, (int)interval.TotalSeconds, r.Nodes, r.Pods, r.Workloads), stoppingToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Reading the Kubernetes API failed: {Reason}", ex.Message);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Kubernetes collection failed; will retry next interval.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
