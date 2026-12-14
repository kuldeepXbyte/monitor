namespace NexGuard.API.Security;

public static class TimeUtil
{
    /// <summary>Unspecified-kind values (no zone in the input) are treated as UTC, never as server-local time.</summary>
    public static DateTime ToUtc(this DateTime d) => d.Kind switch
    {
        DateTimeKind.Utc => d,
        DateTimeKind.Local => d.ToUniversalTime(),
        _ => DateTime.SpecifyKind(d, DateTimeKind.Utc),
    };
}
