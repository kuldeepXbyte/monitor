namespace NexGuard.API;

public sealed class AppOptions
{
    public const string Section = "App";

    /// <summary>
    /// Public base URL of the web UI (e.g. https://nexguard.example.com). Used for links in emails. It is configured, never
    /// taken from the request, so a forged Host header cannot poison a verification link.
    /// </summary>
    public string? PublicUrl { get; set; }

    /// <summary>A link into the web UI carrying a one-time token, e.g. <c>LinkTo("reset-password", token)</c>.</summary>
    public string LinkTo(string path, string token) => $"{PublicUrl!.TrimEnd('/')}/{path}?token={token}";
}
