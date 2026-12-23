using dSecure.Domain;

namespace dSecure.API.Billing;

/// <summary>What a plan allows. Null = unlimited.</summary>
public sealed record PlanLimits(int? Members, int? Applications, int? Hosts, int? LogRetentionDays);

/// <summary>The limits that apply to one organization right now: its plan, lowered or raised by any customer-specific override a super admin set.</summary>
public sealed record EffectiveLimits(int? Members, int? Applications, int? Hosts, int? LogRetentionCapDays);

/// <summary>
/// The plans we sell and their limits. This is the one place to change them. Prices are not here: until a payment provider is wired in,
/// a super admin assigns the plan after a sale (<c>PUT /api/admin/organizations/{id}/plan</c>).
/// </summary>
public static class PlanCatalog
{
    private static readonly Dictionary<PlanTier, PlanLimits> Plans = new()
    {
        [PlanTier.Trial] = new(Members: 5, Applications: 5, Hosts: 10, LogRetentionDays: 14),
        [PlanTier.Starter] = new(Members: 5, Applications: 5, Hosts: 10, LogRetentionDays: 14),
        [PlanTier.Team] = new(Members: 25, Applications: 25, Hosts: 50, LogRetentionDays: 30),
        [PlanTier.Business] = new(Members: 100, Applications: 100, Hosts: 250, LogRetentionDays: 90),
        [PlanTier.Internal] = new(null, null, null, null),
    };

    /// <summary>The plans a customer can buy (shown on the Billing page). Trial and Internal are not for sale.</summary>
    public static readonly IReadOnlyList<PlanTier> ForSale = [PlanTier.Starter, PlanTier.Team, PlanTier.Business];

    public static PlanLimits Limits(PlanTier plan) => Plans[plan];

    public static string DisplayName(PlanTier plan) => plan == PlanTier.Internal ? "Internal" : plan.ToString();

    public static PlanStatus Status(PlanTier plan, DateTime? endsAt, DateTime nowUtc)
    {
        if (plan == PlanTier.Internal) return PlanStatus.Active;
        if (endsAt is { } end && end <= nowUtc) return PlanStatus.Expired;
        return plan == PlanTier.Trial ? PlanStatus.Trial : PlanStatus.Active;
    }

    public static bool IsExpired(PlanTier plan, DateTime? endsAt, DateTime nowUtc) => Status(plan, endsAt, nowUtc) == PlanStatus.Expired;

    /// <summary>A super admin's member/application override replaces the plan's number (either direction). The retention override can only lower the plan's ceiling.</summary>
    public static EffectiveLimits Effective(PlanTier plan, int? maxMembers, int? maxApplications, int? retentionCapOverride)
    {
        var p = Plans[plan];
        return new EffectiveLimits(maxMembers ?? p.Members, maxApplications ?? p.Applications, p.Hosts,
            retentionCapOverride is { } o && p.LogRetentionDays is { } pd ? Math.Min(o, pd) : retentionCapOverride ?? p.LogRetentionDays);
    }

    /// <summary>The retention ceiling to hand to <c>RetentionOptions</c> for an organization (the stricter of its plan and any override).</summary>
    public static int? RetentionCap(PlanTier plan, int? retentionCapOverride) => Effective(plan, null, null, retentionCapOverride).LogRetentionCapDays;
}

public sealed class BillingOptions
{
    public const string Section = "Billing";

    /// <summary>Days of free use a new sign-up gets (1..90). 0 = no trial: the organization must be given a plan first.</summary>
    public int TrialDays { get; set; } = 14;

    /// <summary>Where the Billing page sends someone who wants to buy or change a plan (a sales page, or <c>mailto:</c>). Empty = no button.</summary>
    public string? ContactUrl { get; set; }

    public DateTime TrialEnd(DateTime nowUtc) => nowUtc.AddDays(Math.Clamp(TrialDays, 0, 90));
    public DateTime TrialEnd(DateTime nowUtc, int? days) => nowUtc.AddDays(days is { } d ? Math.Clamp(d, 1, 90) : Math.Clamp(TrialDays, 0, 90));
}
