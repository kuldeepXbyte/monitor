namespace NexGuard.API.Accounts;

/// <summary>Config section <c>Account</c>: lifetimes and limits for password reset, invitations and MFA.</summary>
public sealed class AccountOptions
{
    public const string Section = "Account";

    /// <summary>How long an emailed password-reset link works.</summary>
    public int PasswordResetMinutes { get; set; } = 60;
    /// <summary>How long an emailed team invitation works.</summary>
    public int InvitationDays { get; set; } = 7;
    /// <summary>Name shown in the user's authenticator app.</summary>
    public string MfaIssuer { get; set; } = "NexGuard";
    /// <summary>Consecutive wrong MFA codes before MFA verification is locked for that user.</summary>
    public int MfaMaxFailedAttempts { get; set; } = 5;
    public int MfaLockoutMinutes { get; set; } = 15;
}
