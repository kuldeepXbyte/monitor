namespace NexGuard.Domain;

/// <summary>
/// What an organization has bought. Persisted as text, so do not rename members.
/// <see cref="Trial"/> is the free period every new sign-up gets; <see cref="Internal"/> is the platform operator's own organization (no limits, never expires).
/// </summary>
public enum PlanTier { Trial = 0, Starter = 1, Team = 2, Business = 3, Internal = 4 }

/// <summary>Where an organization stands: inside its trial, on a paid plan, or with nothing valid (everything except billing/sign-in is refused).</summary>
public enum PlanStatus { Trial, Active, Expired }
