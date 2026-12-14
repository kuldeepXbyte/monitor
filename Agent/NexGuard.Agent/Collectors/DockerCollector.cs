using System.IO.Pipes;
using System.Net.Sockets;
using System.Text.Json;
using NexGuard.Domain;

namespace NexGuard.Agent.Collectors;

/// <summary>
/// Reads containers from the Docker Engine API over its local unix socket (Linux) or named pipe (Windows). Returns null when Docker
/// is not reachable, which the server shows as "no container data" rather than "no containers".
/// </summary>
public sealed class DockerCollector(AgentOptions options, ILogger<DockerCollector> log) : IDisposable
{
    private const int Parallelism = 8;
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(12);
    private readonly Lazy<HttpClient?> _client = new(() => Create(options));
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long Rx, long Tx, DateTime At)> _prevNet = new();
    private bool _loggedUnavailable;

    public static HttpClient? Create(AgentOptions o)
    {
        if (!o.Docker.Enabled) return null;
        var host = Environment.GetEnvironmentVariable("DOCKER_HOST");
        Func<CancellationToken, ValueTask<Stream>>? connect = null;
        if (!string.IsNullOrWhiteSpace(host) && host.StartsWith("unix://", StringComparison.Ordinal))
        {
            var path = host["unix://".Length..];
            connect = ct => ConnectUnix(path, ct);
        }
        else if (!string.IsNullOrWhiteSpace(host) && host.StartsWith("npipe://", StringComparison.Ordinal))
        {
            var pipe = host["npipe://".Length..].Replace("//./pipe/", "").Replace("/./pipe/", "").Trim('/');
            connect = ct => ConnectPipe(string.IsNullOrEmpty(pipe) ? "docker_engine" : pipe, ct);
        }
        else if (OperatingSystem.IsWindows()) connect = ct => ConnectPipe("docker_engine", ct);
        else if (File.Exists("/var/run/docker.sock")) connect = ct => ConnectUnix("/var/run/docker.sock", ct);
        if (connect is null) return null;

        var handler = new SocketsHttpHandler { ConnectCallback = (_, ct) => connect(ct) };
        return new HttpClient(handler) { BaseAddress = new Uri("http://docker/"), Timeout = CallTimeout };
    }

    private static async ValueTask<Stream> ConnectUnix(string path, CancellationToken ct)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try { await socket.ConnectAsync(new UnixDomainSocketEndPoint(path), ct); return new NetworkStream(socket, ownsSocket: true); }
        catch { socket.Dispose(); throw; }
    }

    private static async ValueTask<Stream> ConnectPipe(string name, CancellationToken ct)
    {
        var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        try { await pipe.ConnectAsync(3000, ct); return pipe; }
        catch { await pipe.DisposeAsync(); throw; }
    }

    /// <summary>(containers, docker version) or null when Docker cannot be reached.</summary>
    public async Task<(List<ContainerInfo> Containers, string? Version)?> CollectAsync(CancellationToken ct)
    {
        var client = _client.Value;
        if (client is null) return null;
        try
        {
            var version = await GetJsonAsync(client, "version", ct);
            var list = await GetJsonAsync(client, "containers/json?all=1", ct);
            var now = DateTime.UtcNow;
            var items = list.EnumerateArray().Select(c => (Id: c.GetProperty("Id").GetString() ?? "", Json: c.Clone())).ToList();

            var results = new ContainerInfo?[items.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct }, async (i, token) =>
            {
                try { results[i] = await DescribeAsync(client, items[i].Id, items[i].Json, now, token); }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
                {
                    log.LogDebug(ex, "Container {Id} could not be read", items[i].Id);
                    results[i] = Basic(items[i].Id, items[i].Json, 0, 0, 0, 0, 0, 0);
                }
            });

            var ids = items.Select(i => i.Id).ToHashSet();
            foreach (var gone in _prevNet.Keys.Where(k => !ids.Contains(k)).ToList()) _prevNet.TryRemove(gone, out _);
            _loggedUnavailable = false;
            return (results.Where(r => r is not null).Select(r => r!).ToList(), version.TryGetProperty("Version", out var v) ? v.GetString() : null);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException or TaskCanceledException or JsonException or UnauthorizedAccessException)
        {
            if (!_loggedUnavailable) log.LogInformation("Docker is not reachable ({Reason}); container monitoring is off until it is.", ex.Message);
            _loggedUnavailable = true;
            return null;
        }
    }

    private async Task<ContainerInfo> DescribeAsync(HttpClient client, string id, JsonElement summary, DateTime now, CancellationToken ct)
    {
        var state = summary.TryGetProperty("State", out var s) ? s.GetString() : null;
        var restarts = 0;
        try
        {
            var inspect = await GetJsonAsync(client, $"containers/{id}/json", ct);
            if (inspect.TryGetProperty("RestartCount", out var rc) && rc.TryGetInt32(out var r)) restarts = r;
        }
        catch (HttpRequestException) { /* the container may have been removed between the list and the inspect */ }
        if (state != "running") return Basic(id, summary, 0, 0, 0, 0, 0, restarts);

        var stats = await GetJsonAsync(client, $"containers/{id}/stats?stream=false", ct);
        var cpu = DockerStats.CpuPercent(stats);
        var (mem, limit) = DockerStats.Memory(stats);
        var (rx, tx) = DockerStats.Network(stats);
        double rxRate = 0, txRate = 0;
        if (_prevNet.TryGetValue(id, out var prev) && now > prev.At && rx >= prev.Rx && tx >= prev.Tx)
        {
            var secs = (now - prev.At).TotalSeconds;
            rxRate = (rx - prev.Rx) / secs;
            txRate = (tx - prev.Tx) / secs;
        }
        _prevNet[id] = (rx, tx, now);
        return Basic(id, summary, cpu, mem, limit, rxRate, txRate, restarts);
    }

    private static ContainerInfo Basic(string id, JsonElement summary, double cpu, long mem, long limit, double rx, double tx, int restarts)
    {
        var name = summary.TryGetProperty("Names", out var names) && names.ValueKind == JsonValueKind.Array && names.GetArrayLength() > 0 ? names[0].GetString()?.TrimStart('/') : null;
        return new ContainerInfo(
            id.Length > 12 ? id[..12] : id, name ?? id, summary.TryGetProperty("Image", out var img) ? img.GetString() ?? "" : "",
            summary.TryGetProperty("State", out var st) ? st.GetString() ?? "unknown" : "unknown",
            summary.TryGetProperty("Status", out var status) ? status.GetString() : null, cpu, mem, limit, rx, tx, restarts);
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient client, string path, CancellationToken ct)
    {
        using var res = await client.GetAsync(path, ct);
        res.EnsureSuccessStatusCode();
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        return (await JsonDocument.ParseAsync(stream, cancellationToken: ct)).RootElement.Clone();
    }

    public void Dispose() { if (_client.IsValueCreated) _client.Value?.Dispose(); }
}
