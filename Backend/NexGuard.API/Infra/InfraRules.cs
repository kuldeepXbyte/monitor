using System.Text.Json;
using NexGuard.Domain;

namespace NexGuard.API.Infra;

/// <summary>The rules for "is it up / healthy", in one place so the API, the alert evaluator and the tests agree.</summary>
public static class InfraRules
{
    public const string Up = "up", Down = "down", Stale = "stale";
    public const double DiskNearlyFullPercent = 85;
    public static readonly string[] HostMetricNames = ["cpu", "memory", "swap", "disk", "load"];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Seconds without a report after which something is considered gone: three intervals, never less than 90 s.</summary>
    public static TimeSpan Grace(int intervalSeconds) => TimeSpan.FromSeconds(Math.Max(90, 3 * Math.Clamp(intervalSeconds, 5, 3600)));

    public static string HostStatus(InfraHost h, DateTime now) => now - h.LastSeenAt <= Grace(h.IntervalSeconds) ? Up : Down;
    public static string ClusterStatus(KubernetesCluster c, DateTime now) => now - c.LastSeenAt <= Grace(c.IntervalSeconds) ? Up : Stale;

    public static T? Read<T>(string? json) where T : class
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; } // a snapshot written by an older shape is shown as "no detail", never an error page
    }

    /// <summary>A pod is healthy when it is running with all containers ready, or has completed (jobs).</summary>
    public static bool PodHealthy(K8sPod p) =>
        p.Phase == "Succeeded" || (p.Phase == "Running" && p.TotalContainers > 0 && p.ReadyContainers == p.TotalContainers);
}
