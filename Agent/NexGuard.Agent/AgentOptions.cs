namespace NexGuard.Agent;

/// <summary>Configuration section <c>Agent</c> (appsettings.json or <c>Agent__*</c> environment variables).</summary>
public sealed class AgentOptions
{
    public const string Section = "Agent";

    /// <summary>Base address of the NexGuard API, e.g. https://nexguard.example.com (no trailing path).</summary>
    public string ServerUrl { get; set; } = "";
    /// <summary>An application API key (shown once when it is created in the web UI).</summary>
    public string ApiKey { get; set; } = "";
    public int IntervalSeconds { get; set; } = 30;
    /// <summary>Overrides the machine name shown in NexGuard.</summary>
    public string HostName { get; set; } = "";
    /// <summary>Where /proc is mounted. Set to /host/proc when the agent runs in a container that has the host's /proc mounted.</summary>
    public string ProcPath { get; set; } = "/proc";
    /// <summary>Windows service names or systemd units whose state is reported.</summary>
    public List<string> Services { get; set; } = [];
    /// <summary>Availability probes: Target is host:port (TCP) or an http(s) URL.</summary>
    public List<CheckOptions> Checks { get; set; } = [];
    public HostMetricsOptions HostMetrics { get; set; } = new();
    public DockerOptions Docker { get; set; } = new();
    public KubernetesOptions Kubernetes { get; set; } = new();

    public TimeSpan Interval => TimeSpan.FromSeconds(Math.Clamp(IntervalSeconds, 5, 3600));

    public sealed class CheckOptions
    {
        public string Name { get; set; } = "";
        public string Target { get; set; } = "";
    }
    public sealed class HostMetricsOptions { public bool Enabled { get; set; } = true; }
    /// <summary>Docker is used when its socket / pipe is reachable; set Enabled=false to never look.</summary>
    public sealed class DockerOptions { public bool Enabled { get; set; } = true; }
    public sealed class KubernetesOptions
    {
        public bool Enabled { get; set; }
        public string ClusterName { get; set; } = "";
        public int IntervalSeconds { get; set; } = 60;
    }
}
