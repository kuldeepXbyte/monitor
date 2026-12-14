namespace NexGuard.API.Logs;

public sealed class LogOptions
{
    public const string Section = "Logs";

    /// <summary>Most rows one export returns; the rest is reported as truncated.</summary>
    public int MaxExportRows { get; set; } = 50_000;
}
