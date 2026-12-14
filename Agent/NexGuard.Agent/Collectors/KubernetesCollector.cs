using System.Net.Http.Headers;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using NexGuard.Domain;

namespace NexGuard.Agent.Collectors;

public sealed record ClusterReading(string? Version, List<K8sNode> Nodes, List<K8sPod> Pods, List<K8sWorkload> Workloads);

/// <summary>
/// Reads a cluster through the Kubernetes API using the pod's own service account (in-cluster config). Needs read-only access to
/// nodes, pods and apps workloads (see deploy/kubernetes.yaml). Usage numbers need metrics-server and are simply left out without it.
/// </summary>
public sealed class KubernetesCollector(ILogger<KubernetesCollector> log) : IDisposable
{
    private const string AccountDir = "/var/run/secrets/kubernetes.io/serviceaccount";
    private const int PageSize = 500;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private readonly Lazy<HttpClient?> _client = new(CreateClient);

    public static bool InCluster => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST")) && File.Exists(Path.Combine(AccountDir, "token"));

    private static HttpClient? CreateClient()
    {
        if (!InCluster) return null;
        var host = Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_HOST")!;
        var port = Environment.GetEnvironmentVariable("KUBERNETES_SERVICE_PORT") ?? "443";
        var handler = new SocketsHttpHandler();
        var caPath = Path.Combine(AccountDir, "ca.crt");
        if (File.Exists(caPath))
        {
            // Trust only the cluster CA for this connection.
            var ca = X509CertificateLoader.LoadCertificateFromFile(caPath);
            handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, chain, _) =>
            {
                if (cert is null || chain is null) return false;
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(ca);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                return chain.Build(new X509Certificate2(cert));
            };
        }
        var hostPart = host.Contains(':') ? $"[{host}]" : host;
        return new HttpClient(handler) { BaseAddress = new Uri($"https://{hostPart}:{port}/"), Timeout = Timeout };
    }

    public async Task<ClusterReading?> CollectAsync(CancellationToken ct)
    {
        var client = _client.Value;
        if (client is null) { log.LogWarning("Kubernetes monitoring is enabled but the agent is not running inside a cluster."); return null; }

        var version = (await TryGetAsync(client, "version", ct))?.GetPropertyOrDefault("gitVersion");
        var nodeItems = await ListAsync(client, "api/v1/nodes", ct);
        var podItems = await ListAsync(client, "api/v1/pods", ct);

        var nodeMetrics = await MetricsAsync(client, "apis/metrics.k8s.io/v1beta1/nodes", ct);
        var podMetrics = await MetricsAsync(client, "apis/metrics.k8s.io/v1beta1/pods", ct);

        var pods = podItems.Select(p => ToPod(p, podMetrics)).ToList();
        var podsPerNode = pods.Where(p => p.Node is not null && p.Phase is "Running" or "Pending").GroupBy(p => p.Node!).ToDictionary(g => g.Key, g => g.Count());
        var nodes = nodeItems.Select(n => ToNode(n, nodeMetrics, podsPerNode)).ToList();

        var workloads = new List<K8sWorkload>();
        foreach (var (path, kind) in new[] { ("apis/apps/v1/deployments", "Deployment"), ("apis/apps/v1/statefulsets", "StatefulSet"), ("apis/apps/v1/daemonsets", "DaemonSet") })
        {
            try { workloads.AddRange((await ListAsync(client, path, ct)).Select(w => ToWorkload(w, kind))); }
            catch (HttpRequestException ex) { log.LogWarning("Cannot list {Kind}s ({Reason}); check the agent's ClusterRole.", kind, ex.Message); }
        }
        return new ClusterReading(version, nodes, pods, workloads);
    }

    // ------------------------------------------------------------------ mapping (static for tests)
    public static K8sPod ToPod(JsonElement p, Dictionary<string, JsonElement> metrics)
    {
        var meta = p.GetProperty("metadata");
        var ns = meta.GetPropertyOrDefault("namespace") ?? "";
        var name = meta.GetPropertyOrDefault("name") ?? "?";
        var spec = p.TryGetProperty("spec", out var sp) ? sp : default;
        var status = p.TryGetProperty("status", out var st) ? st : default;

        var total = spec.ValueKind == JsonValueKind.Object && spec.TryGetProperty("containers", out var cs) ? cs.GetArrayLength() : 0;
        int ready = 0, restarts = 0;
        string? reason = status.ValueKind == JsonValueKind.Object ? status.GetPropertyOrDefault("reason") : null;
        if (status.ValueKind == JsonValueKind.Object && status.TryGetProperty("containerStatuses", out var statuses))
            foreach (var c in statuses.EnumerateArray())
            {
                if (c.TryGetProperty("ready", out var r) && r.ValueKind == JsonValueKind.True) ready++;
                restarts += c.TryGetProperty("restartCount", out var rc) && rc.TryGetInt32(out var n) ? n : 0;
                if (c.TryGetProperty("state", out var state))
                    foreach (var key in new[] { "waiting", "terminated" })
                        if (reason is null && state.TryGetProperty(key, out var detail) && detail.GetPropertyOrDefault("reason") is { } rs && rs != "Completed") reason = rs;
            }

        string? ownerKind = null, ownerName = null;
        if (meta.TryGetProperty("ownerReferences", out var owners) && owners.ValueKind == JsonValueKind.Array && owners.GetArrayLength() > 0)
        {
            (ownerKind, ownerName) = (owners[0].GetPropertyOrDefault("kind"), owners[0].GetPropertyOrDefault("name"));
            // pods of a Deployment are owned by its ReplicaSet "<deployment>-<hash>"
            if (ownerKind == "ReplicaSet" && ownerName is not null && ownerName.LastIndexOf('-') is > 0 and var dash) { ownerKind = "Deployment"; ownerName = ownerName[..dash]; }
        }

        double? cpu = null;
        long? mem = null;
        if (metrics.TryGetValue($"{ns}/{name}", out var m) && m.TryGetProperty("containers", out var mc))
        {
            double c = 0, b = 0;
            foreach (var x in mc.EnumerateArray())
                if (x.TryGetProperty("usage", out var u)) { c += Parsers.Quantity(u.GetPropertyOrDefault("cpu")) ?? 0; b += Parsers.Quantity(u.GetPropertyOrDefault("memory")) ?? 0; }
            (cpu, mem) = (c, (long)b);
        }
        return new K8sPod(ns, name, spec.ValueKind == JsonValueKind.Object ? spec.GetPropertyOrDefault("nodeName") : null,
            status.ValueKind == JsonValueKind.Object ? status.GetPropertyOrDefault("phase") ?? "Unknown" : "Unknown", ready, total, restarts, ownerKind, ownerName, cpu, mem, reason);
    }

    public static K8sNode ToNode(JsonElement n, Dictionary<string, JsonElement> metrics, Dictionary<string, int> podsPerNode)
    {
        var name = n.GetProperty("metadata").GetPropertyOrDefault("name") ?? "?";
        var status = n.GetProperty("status");
        var ready = false;
        var pressure = new List<string>();
        if (status.TryGetProperty("conditions", out var conds))
            foreach (var c in conds.EnumerateArray())
            {
                var type = c.GetPropertyOrDefault("type");
                var on = c.GetPropertyOrDefault("status") == "True";
                if (type == "Ready") ready = on;
                else if (on && type is "MemoryPressure" or "DiskPressure" or "PIDPressure" or "NetworkUnavailable") pressure.Add(type!);
            }
        var roles = n.GetProperty("metadata").TryGetProperty("labels", out var labels)
            ? string.Join(",", labels.EnumerateObject().Where(l => l.Name.StartsWith("node-role.kubernetes.io/", StringComparison.Ordinal)).Select(l => l.Name["node-role.kubernetes.io/".Length..]))
            : "";
        var cap = status.TryGetProperty("capacity", out var capacity) ? capacity : default;
        var alloc = status.TryGetProperty("allocatable", out var allocatable) ? allocatable : default;
        double? cpuUse = null;
        long? memUse = null;
        if (metrics.TryGetValue(name, out var m) && m.TryGetProperty("usage", out var u))
        {
            cpuUse = Parsers.Quantity(u.GetPropertyOrDefault("cpu"));
            memUse = Parsers.Quantity(u.GetPropertyOrDefault("memory")) is { } b ? (long)b : null;
        }
        return new K8sNode(name, ready, roles.Length == 0 ? null : roles,
            status.TryGetProperty("nodeInfo", out var info) ? info.GetPropertyOrDefault("kubeletVersion") : null,
            cap.ValueKind == JsonValueKind.Object ? Parsers.Quantity(cap.GetPropertyOrDefault("cpu")) ?? 0 : 0,
            cap.ValueKind == JsonValueKind.Object ? (long)(Parsers.Quantity(cap.GetPropertyOrDefault("memory")) ?? 0) : 0,
            cpuUse, memUse, podsPerNode.GetValueOrDefault(name),
            alloc.ValueKind == JsonValueKind.Object ? (int)(Parsers.Quantity(alloc.GetPropertyOrDefault("pods")) ?? 0) : 0,
            pressure.Count == 0 ? null : string.Join(",", pressure));
    }

    public static K8sWorkload ToWorkload(JsonElement w, string kind)
    {
        var meta = w.GetProperty("metadata");
        var spec = w.TryGetProperty("spec", out var s) ? s : default;
        var st = w.TryGetProperty("status", out var x) ? x : default;
        int Int(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.TryGetInt32(out var n) ? n : 0;
        var (desired, ready) = kind == "DaemonSet"
            ? (Int(st, "desiredNumberScheduled"), Int(st, "numberReady"))
            : (Int(spec, "replicas") is var r && spec.ValueKind == JsonValueKind.Object && spec.TryGetProperty("replicas", out _) ? r : 1, Int(st, "readyReplicas"));
        return new K8sWorkload(meta.GetPropertyOrDefault("namespace") ?? "", kind, meta.GetPropertyOrDefault("name") ?? "?", desired, ready);
    }

    // ------------------------------------------------------------------ HTTP
    private async Task<List<JsonElement>> ListAsync(HttpClient client, string path, CancellationToken ct)
    {
        var items = new List<JsonElement>();
        string? cont = null;
        do
        {
            var url = $"{path}?limit={PageSize}" + (cont is null ? "" : $"&continue={Uri.EscapeDataString(cont)}");
            var doc = await GetAsync(client, url, ct);
            if (doc.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array) items.AddRange(arr.EnumerateArray().Select(e => e.Clone()));
            cont = doc.TryGetProperty("metadata", out var meta) ? meta.GetPropertyOrDefault("continue") : null;
        } while (!string.IsNullOrEmpty(cont));
        return items;
    }

    private async Task<Dictionary<string, JsonElement>> MetricsAsync(HttpClient client, string path, CancellationToken ct)
    {
        var result = new Dictionary<string, JsonElement>();
        try
        {
            foreach (var item in await ListAsync(client, path, ct))
            {
                var meta = item.GetProperty("metadata");
                var ns = meta.GetPropertyOrDefault("namespace");
                result[ns is null ? meta.GetPropertyOrDefault("name") ?? "" : $"{ns}/{meta.GetPropertyOrDefault("name")}"] = item;
            }
        }
        catch (HttpRequestException ex) { log.LogDebug("metrics-server is not available ({Reason}); usage is left out.", ex.Message); }
        return result;
    }

    private async Task<JsonElement?> TryGetAsync(HttpClient client, string path, CancellationToken ct)
    {
        try { return await GetAsync(client, path, ct); }
        catch (HttpRequestException) { return null; }
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        // The token is re-read each time: Kubernetes rotates projected service account tokens.
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (await File.ReadAllTextAsync(Path.Combine(AccountDir, "token"), ct)).Trim());
        using var res = await client.SendAsync(req, ct);
        res.EnsureSuccessStatusCode();
        await using var stream = await res.Content.ReadAsStreamAsync(ct);
        return (await JsonDocument.ParseAsync(stream, cancellationToken: ct)).RootElement.Clone();
    }

    public void Dispose() { if (_client.IsValueCreated) _client.Value?.Dispose(); }
}

internal static class JsonExtensions
{
    public static string? GetPropertyOrDefault(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static string? GetPropertyOrDefault(this JsonElement? e, string name) => e is { } x ? x.GetPropertyOrDefault(name) : null;
}
