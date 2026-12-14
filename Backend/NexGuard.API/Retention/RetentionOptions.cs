namespace NexGuard.API.Retention;

public sealed class RetentionOptions
{
    public const string Section = "Retention";

    /// <summary>Runs the background cleanup. Off = nothing is ever deleted.</summary>
    public bool Enabled { get; set; } = true;
    public int IntervalMinutes { get; set; } = 60;
    /// <summary>Days of logs kept for an organization that has not chosen its own.</summary>
    public int DefaultLogDays { get; set; } = 30;
    /// <summary>Upper bound an organization may choose. This is the stand-in for a subscription limit until plans exist.</summary>
    public int MaxLogDays { get; set; } = 365;
    /// <summary>Rows deleted per statement, and statements per organization per cycle (bounds the work of one cycle).</summary>
    public int BatchSize { get; set; } = 5000;
    public int MaxBatchesPerOrganization { get; set; } = 100;
    /// <summary>Days of host readings (CPU/memory/disk/network history and uptime) kept for every organization.</summary>
    public int InfraSampleDays { get; set; } = 30;

    public int MaxDays => Math.Max(1, MaxLogDays);

    /// <summary>The ceiling for one organization: the server maximum, lowered by a super admin's customer-specific cap.</summary>
    public int CeilingDays(int? organizationCap) => Math.Clamp(organizationCap ?? MaxDays, 1, MaxDays);

    /// <summary>The retention that applies to an organization: its own choice, else the default, never outside 1..ceiling.</summary>
    public int EffectiveLogDays(int? organizationChoice, int? organizationCap = null) =>
        Math.Clamp(organizationChoice ?? DefaultLogDays, 1, CeilingDays(organizationCap));
}
