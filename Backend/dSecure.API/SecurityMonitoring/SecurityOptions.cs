namespace dSecure.API.SecurityMonitoring;

public sealed class SecurityOptions
{
    public const string Section = "Security";

    /// <summary>Inspect incoming telemetry for threats.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Download the public block lists in <see cref="Feeds"/>.</summary>
    public bool FeedsEnabled { get; set; } = true;
    public int FeedIntervalHours { get; set; } = 12;
    public List<FeedSource> Feeds { get; set; } = [];
    /// <summary>Days a security event is kept after it was last seen.</summary>
    public int EventDays { get; set; } = 90;

    public sealed class FeedSource
    {
        public string Name { get; set; } = "";
        public string Url { get; set; } = "";
    }
}
