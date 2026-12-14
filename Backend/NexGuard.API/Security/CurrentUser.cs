using System.Security.Claims;
using NexGuard.Domain;

namespace NexGuard.API.Security;

/// <summary>
/// Identity of the caller, read only from the validated token.
/// The organization is never taken from request bodies, routes or query strings.
/// </summary>
public static class CurrentUserExtensions
{
    public static Guid UserId(this ClaimsPrincipal p) => Guid.Parse(p.FindFirstValue(Claims.UserId)!);
    public static Guid OrgId(this ClaimsPrincipal p) => Guid.Parse(p.FindFirstValue(Claims.OrgId)!);
    public static Guid AppId(this ClaimsPrincipal p) => Guid.Parse(p.FindFirstValue(Claims.AppId)!);
    public static OrgRole Role(this ClaimsPrincipal p) => Enum.Parse<OrgRole>(p.FindFirstValue(Claims.Role)!);
}

public static class Policies
{
    /// <summary>Developer, Administrator or Owner.</summary>
    public const string CanWrite = "CanWrite";
    /// <summary>Administrator or Owner: manage members, invitations, organization settings and read the audit log.</summary>
    public const string CanAdminister = "CanAdminister";
    /// <summary>The platform operator (and, when <c>SuperAdmin:RequireMfa</c> is on, only with MFA enabled). Never granted to impersonation sessions.</summary>
    public const string SuperAdmin = "SuperAdmin";
}
