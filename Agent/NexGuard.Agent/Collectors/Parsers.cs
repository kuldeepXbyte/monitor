using System.Globalization;

namespace NexGuard.Agent.Collectors;

/// <summary>Pure parsers for Linux /proc files and Kubernetes quantities, kept separate so they can be tested without a machine.</summary>
public static class Parsers
{
    /// <summary>The aggregate "cpu" line of /proc/stat → (busy jiffies, total jiffies). Idle includes iowait.</summary>
    public static (long Busy, long Total)? ParseProcStatCpu(string content)
    {
        foreach (var raw in content.Split('\n'))
        {
            var line = raw.TrimEnd();
            if (!line.StartsWith("cpu ", StringComparison.Ordinal)) continue;
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(x => long.TryParse(x, out var v) ? v : 0).ToArray();
            if (f.Length < 4) return null;
            // user nice system idle iowait irq softirq steal …
            var idle = f[3] + (f.Length > 4 ? f[4] : 0);
            var total = f.Take(8).Sum();
            return (total - idle, total);
        }
        return null;
    }

    /// <summary>/proc/meminfo → total, used (total − available), swap total, swap used. Values in bytes.</summary>
    public static (long Total, long Used, long SwapTotal, long SwapUsed) ParseMeminfo(string content)
    {
        var kb = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var line in content.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var num = new string(line[(colon + 1)..].Where(char.IsDigit).ToArray());
            if (long.TryParse(num, out var v)) kb[line[..colon]] = v * 1024;
        }
        long Get(string k) => kb.GetValueOrDefault(k);
        var total = Get("MemTotal");
        var available = kb.TryGetValue("MemAvailable", out var a) ? a : Get("MemFree") + Get("Buffers") + Get("Cached");
        return (total, Math.Max(0, total - available), Get("SwapTotal"), Math.Max(0, Get("SwapTotal") - Get("SwapFree")));
    }

    public static double? ParseLoad1(string content) =>
        double.TryParse(content.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    public static long? ParseUptimeSeconds(string content) =>
        double.TryParse(content.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? (long)v : null;

    /// <summary>
    /// A Kubernetes resource quantity ("250m", "1500000n", "128974848", "129Mi", "1Gi", "2G") as a plain number
    /// (cores for CPU, bytes for memory). Null when it cannot be read.
    /// </summary>
    public static double? Quantity(string? q)
    {
        if (string.IsNullOrWhiteSpace(q)) return null;
        q = q.Trim();
        (string Suffix, double Factor)[] suffixes =
        [
            ("Ki", 1024), ("Mi", 1024d * 1024), ("Gi", 1024d * 1024 * 1024), ("Ti", Math.Pow(1024, 4)), ("Pi", Math.Pow(1024, 5)), ("Ei", Math.Pow(1024, 6)),
            ("n", 1e-9), ("u", 1e-6), ("m", 1e-3), ("k", 1e3), ("K", 1e3), ("M", 1e6), ("G", 1e9), ("T", 1e12), ("P", 1e15), ("E", 1e18),
        ];
        foreach (var (suffix, factor) in suffixes)
            if (q.EndsWith(suffix, StringComparison.Ordinal))
                return double.TryParse(q[..^suffix.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n * factor : null;
        return double.TryParse(q, NumberStyles.Float, CultureInfo.InvariantCulture, out var plain) ? plain : null;
    }
}
