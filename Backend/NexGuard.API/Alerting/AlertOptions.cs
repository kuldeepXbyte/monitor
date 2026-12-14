namespace NexGuard.API.Alerting;

public sealed class AlertOptions
{
    public const string Section = "Alerts";

    /// <summary>Runs the background evaluator. Off = rules are never evaluated (the API still serves them).</summary>
    public bool Enabled { get; set; } = true;
    public int IntervalSeconds { get; set; } = 30;
    /// <summary>
    /// Allows notification channels to target loopback/private addresses. Off by default: with it off, a channel
    /// can only reach public addresses (SSRF protection). Turn on only to test against a local receiver.
    /// </summary>
    public bool AllowPrivateWebhookTargets { get; set; }
    /// <summary>Optional base URL of the NexGuard web UI, used for links in notifications.</summary>
    public string? PublicUrl { get; set; }
}
