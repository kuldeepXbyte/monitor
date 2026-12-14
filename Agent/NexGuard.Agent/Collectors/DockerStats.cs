using System.Text.Json;

namespace NexGuard.Agent.Collectors;

/// <summary>Maths on Docker's <c>/containers/{id}/stats</c> payload (Linux containers).</summary>
public static class DockerStats
{
    /// <summary>CPU % of one core (like <c>docker stats</c>: 100 = one full core, can exceed 100 on several cores).</summary>
    public static double CpuPercent(JsonElement stats)
    {
        var cpu = Num(stats, "cpu_stats", "cpu_usage", "total_usage");
        var preCpu = Num(stats, "precpu_stats", "cpu_usage", "total_usage");
        var sys = Num(stats, "cpu_stats", "system_cpu_usage");
        var preSys = Num(stats, "precpu_stats", "system_cpu_usage");
        var cpuDelta = cpu - preCpu;
        var sysDelta = sys - preSys;
        if (cpuDelta <= 0 || sysDelta <= 0) return 0;
        var cpus = Num(stats, "cpu_stats", "online_cpus");
        if (cpus <= 0 && stats.TryGetProperty("cpu_stats", out var cs) && cs.TryGetProperty("cpu_usage", out var cu) && cu.TryGetProperty("percpu_usage", out var per) && per.ValueKind == JsonValueKind.Array)
            cpus = per.GetArrayLength();
        return cpuDelta / sysDelta * Math.Max(1, cpus) * 100.0;
    }

    /// <summary>Memory in use without reclaimable page cache (what <c>docker stats</c> shows), and the limit.</summary>
    public static (long Used, long Limit) Memory(JsonElement stats)
    {
        var usage = (long)Num(stats, "memory_stats", "usage");
        var cache = (long)Math.Max(Num(stats, "memory_stats", "stats", "inactive_file"), Num(stats, "memory_stats", "stats", "cache"));
        return (Math.Max(0, usage - cache), (long)Num(stats, "memory_stats", "limit"));
    }

    /// <summary>Total bytes received and sent over all of the container's networks (cumulative counters).</summary>
    public static (long Rx, long Tx) Network(JsonElement stats)
    {
        long rx = 0, tx = 0;
        if (stats.TryGetProperty("networks", out var nets) && nets.ValueKind == JsonValueKind.Object)
            foreach (var n in nets.EnumerateObject())
            {
                rx += n.Value.TryGetProperty("rx_bytes", out var r) && r.TryGetInt64(out var rv) ? rv : 0;
                tx += n.Value.TryGetProperty("tx_bytes", out var t) && t.TryGetInt64(out var tv) ? tv : 0;
            }
        return (rx, tx);
    }

    private static double Num(JsonElement e, params string[] path)
    {
        foreach (var p in path)
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return 0;
        return e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var d) ? d : 0;
    }
}
