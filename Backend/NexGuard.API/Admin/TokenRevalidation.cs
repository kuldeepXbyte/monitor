using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Billing;
using NexGuard.API.Security;
using NexGuard.Infrastructure;

namespace NexGuard.API.Admin;

/// <summary>
/// Runs on every JWT request. The token is only a hint: the current database state decides. A removed member, a changed role,
/// a disabled user or a demoted super admin is effective immediately instead of when the 15-minute token expires.
/// </summary>
public static class TokenRevalidation
{
    public static async Task ValidateAsync(TokenValidatedContext ctx)
    {
        var principal = ctx.Principal!;
        var db = ctx.HttpContext.RequestServices.GetRequiredService<AppDbContext>();
        var ct = ctx.HttpContext.RequestAborted;
        var (userId, orgId) = (principal.UserId(), principal.OrgId());

        var info = await db.OrganizationMembers.AsNoTracking()
            .Where(m => m.UserId == userId && m.OrganizationId == orgId)
            .Select(m => new
            {
                m.Role,
                Disabled = m.User!.DisabledAt != null,
                m.User.IsSuperAdmin,
                Mfa = m.User.MfaEnabledAt != null,
                Suspended = m.Organization!.SuspendedAt != null,
                m.Organization.Plan,
                m.Organization.PlanEndsAt,
            })
            .FirstOrDefaultAsync(ct);
        if (info is null) { ctx.Fail("Not a member of this organization any more."); return; }
        if (info.Disabled) { ctx.Fail("This account has been disabled."); return; }

        var identity = (ClaimsIdentity)principal.Identity!;
        foreach (var c in identity.FindAll(Claims.Role).ToList()) identity.RemoveClaim(c);
        identity.AddClaim(new Claim(Claims.Role, info.Role.ToString()));

        // A support session is only valid while the super admin who opened it still is one. It never carries super admin rights itself.
        var impersonator = principal.FindFirstValue(Claims.Impersonator);
        if (impersonator is not null)
        {
            if (!Guid.TryParse(impersonator, out var adminId)
                || !await db.Users.AsNoTracking().AnyAsync(u => u.Id == adminId && u.IsSuperAdmin && u.DisabledAt == null, ct))
            { ctx.Fail("The support session is no longer valid."); return; }
        }
        else if (info.IsSuperAdmin)
        {
            identity.AddClaim(new Claim(Claims.SuperAdmin, "1"));
        }

        if (info.Mfa) identity.AddClaim(new Claim(Claims.Mfa, "1"));
        if (info.Suspended) identity.AddClaim(new Claim(Claims.Suspended, "1"));
        if (PlanCatalog.IsExpired(info.Plan, info.PlanEndsAt, DateTime.UtcNow)) identity.AddClaim(new Claim(Claims.PlanExpired, "1"));
    }
}

public sealed class SuperAdminRequirement : IAuthorizationRequirement;

public sealed class SuperAdminHandler(IOptionsMonitor<SuperAdminOptions> options) : AuthorizationHandler<SuperAdminRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, SuperAdminRequirement requirement)
    {
        var user = context.User;
        if (user.HasClaim(Claims.SuperAdmin, "1") && (!options.CurrentValue.RequireMfa || user.HasClaim(Claims.Mfa, "1")))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
