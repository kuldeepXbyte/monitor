namespace NexGuard.API.Admin;

public sealed class SuperAdminOptions
{
    public const string Section = "SuperAdmin";

    /// <summary>
    /// The one platform operator. On startup this account is created if missing (needs <see cref="Password"/>) and flagged
    /// as super admin; any other account that was a super admin is demoted. Empty = the portal has no operator.
    /// </summary>
    public string? Email { get; set; }
    /// <summary>Used only to create the account the first time. Never changes an existing account's password. Put it in the environment or .env, not in committed files.</summary>
    public string? Password { get; set; }
    public string DisplayName { get; set; } = "Platform Admin";
    public string PlatformOrganizationName { get; set; } = "NexGuard Platform";
    /// <summary>When true the admin API refuses an account that has not enabled MFA.</summary>
    public bool RequireMfa { get; set; } = true;
    /// <summary>Lifetime of an impersonation token (read-only, not renewable).</summary>
    public int ImpersonationMinutes { get; set; } = 30;
}
