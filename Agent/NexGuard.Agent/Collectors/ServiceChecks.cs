using System.Diagnostics;
using System.Net.Sockets;
using System.ServiceProcess;
using NexGuard.Domain;

namespace NexGuard.Agent.Collectors;

/// <summary>State of the configured Windows services / systemd units and the TCP/HTTP availability probes.</summary>
public sealed class ServiceChecks(AgentOptions options, IHttpClientFactory http, ILogger<ServiceChecks> log)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(8);

    public async Task<List<ServiceInfo>> ServicesAsync(CancellationToken ct)
    {
        var names = options.Services.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).Distinct().ToList();
        var results = await Task.WhenAll(names.Select(n => OneServiceAsync(n, ct)));
        return [.. results];
    }

    private async Task<ServiceInfo> OneServiceAsync(string name, CancellationToken ct)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var sc = new ServiceController(name);
                var status = sc.Status; // throws InvalidOperationException when the service does not exist
                return new ServiceInfo(name, status == ServiceControllerStatus.Running ? "Running" : "Stopped", status.ToString());
            }
            if (OperatingSystem.IsLinux())
            {
                var (code, output) = await RunAsync("systemctl", ["is-active", name], ct);
                var state = output.Trim();
                return new ServiceInfo(name, state == "active" ? "Running" : state is "inactive" or "failed" or "deactivating" ? "Stopped" : "Unknown", state);
            }
            return new ServiceInfo(name, "Unknown", "Service checks are supported on Windows and Linux.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            log.LogDebug(ex, "Service check for {Service} failed", name);
            return new ServiceInfo(name, "Unknown", "not found or not accessible");
        }
    }

    private static async Task<(int Code, string Output)> RunAsync(string file, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Could not start {file}.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var output = await p.StandardOutput.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);
            return (p.ExitCode, output);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { p.Kill(true); } catch (InvalidOperationException) { /* already gone */ }
            throw new IOException($"{file} did not answer in time.");
        }
    }

    public async Task<List<CheckInfo>> ChecksAsync(CancellationToken ct)
    {
        var list = options.Checks.Where(c => !string.IsNullOrWhiteSpace(c.Target)).ToList();
        var results = await Task.WhenAll(list.Select(c => OneCheckAsync(c, ct)));
        return [.. results];
    }

    private async Task<CheckInfo> OneCheckAsync(AgentOptions.CheckOptions c, CancellationToken ct)
    {
        var target = c.Target.Trim();
        var name = string.IsNullOrWhiteSpace(c.Name) ? target : c.Name.Trim();
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ProbeTimeout);
        try
        {
            if (target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || target.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                using var res = await http.CreateClient("checks").GetAsync(target, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                var ok = (int)res.StatusCode < 400;
                return new CheckInfo(name, "http", target, ok, sw.Elapsed.TotalMilliseconds, ok ? null : $"HTTP {(int)res.StatusCode}");
            }
            var colon = target.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(target[(colon + 1)..], out var port) || port is < 1 or > 65535)
                return new CheckInfo(name, "tcp", target, false, null, "Target must be host:port or an http(s) URL.");
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(target[..colon].Trim('[', ']'), port, cts.Token);
            return new CheckInfo(name, "tcp", target, true, sw.Elapsed.TotalMilliseconds, null);
        }
        catch (Exception ex) when (ex is SocketException or HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            var timedOut = ex is OperationCanceledException;
            return new CheckInfo(name, target.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? "http" : "tcp", target, false, null, timedOut ? "timed out" : ex.Message);
        }
    }
}
