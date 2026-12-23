using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Admin;

public static class GateCodes
{
    public const string Maintenance = "maintenance";
    public const string OrganizationSuspended = "org_suspended";
    public const string PlanRequired = "plan_required";
    public const string ImpersonationReadOnly = "impersonation_read_only";
}

/// <summary>Maintenance state, cached for a few seconds so the request gate does not hit the database on every call.</summary>
public sealed class PlatformSettingsCache(IServiceScopeFactory scopes, IMemoryCache cache)
{
    private const string Key = "platform-settings";
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(5);

    public async Task<(bool Maintenance, string? Message)> GetAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(Key, out (bool, string?) hit)) return hit;
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.PlatformSettings.AsNoTracking().Select(s => new { s.MaintenanceMode, s.MaintenanceMessage }).FirstOrDefaultAsync(ct);
        var value = (row?.MaintenanceMode ?? false, row?.MaintenanceMessage);
        cache.Set(Key, value, Ttl);
        return value;
    }

    public void Invalidate() => cache.Remove(Key);
}

/// <summary>
/// Runs after authentication and before authorization. It enforces, for every API call:
/// impersonation sessions are read-only; maintenance mode stops everything except sign-in, the admin portal and super admins;
/// a suspended organization's members are refused (except to sign out or switch organization);
/// an organization without a valid plan (trial over, paid period ended) is refused with 402 except sign-in, organization switching and the Billing page.
/// </summary>
public sealed class PlatformGateMiddleware(RequestDelegate next, PlatformSettingsCache settings)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        var path = ctx.Request.Path;
        var isApi = path.StartsWithSegments("/api") || path.StartsWithSegments("/v1");
        if (!isApi) { await next(ctx); return; }

        var user = ctx.User;
        var authed = user.Identity?.IsAuthenticated == true;
        var impersonating = authed && user.HasClaim(c => c.Type == Claims.Impersonator);
        var isSuperAdmin = authed && user.HasClaim(Claims.SuperAdmin, "1");

        if (impersonating && !(HttpMethods.IsGet(ctx.Request.Method) || HttpMethods.IsHead(ctx.Request.Method) || HttpMethods.IsOptions(ctx.Request.Method)))
        {
            await Refuse(ctx, 403, GateCodes.ImpersonationReadOnly, "This is a read-only support session. Changes are not allowed while impersonating.");
            return;
        }

        if (!isSuperAdmin && !IsAlwaysAvailable(path))
        {
            var (maintenance, message) = await settings.GetAsync(ctx.RequestAborted);
            if (maintenance)
            {
                ctx.Response.Headers.RetryAfter = "60";
                await Refuse(ctx, 503, GateCodes.Maintenance, string.IsNullOrWhiteSpace(message) ? "dSecure is undergoing maintenance. Please try again shortly." : message);
                return;
            }
        }

        if (authed && !impersonating && user.HasClaim(Claims.Suspended, "1") && !IsAllowedWhenSuspended(path))
        {
            await Refuse(ctx, 403, GateCodes.OrganizationSuspended, "This organization has been suspended. Contact support, or switch to another organization.");
            return;
        }

        // 402: the organization has no valid plan. Support sessions may still look (read-only), so staff can see what the customer sees.
        if (authed && !impersonating && user.HasClaim(Claims.PlanExpired, "1") && !IsAllowedWithoutPlan(path))
        {
            await Refuse(ctx, 402, GateCodes.PlanRequired, "This organization has no active plan. Choose a plan to continue, or switch to another organization.");
            return;
        }

        await next(ctx);
    }

    private static bool IsAllowedWithoutPlan(PathString p) =>
        p.StartsWithSegments("/api/auth") || p.StartsWithSegments("/api/organizations") || p.StartsWithSegments("/api/organization")
        || p.StartsWithSegments("/api/billing") || p.StartsWithSegments("/api/announcements") || p.StartsWithSegments("/api/support");

    private static bool IsAlwaysAvailable(PathString p) =>
        p.StartsWithSegments("/api/auth") || p.StartsWithSegments("/api/admin") || p.StartsWithSegments("/api/announcements");

    private static bool IsAllowedWhenSuspended(PathString p) =>
        p.StartsWithSegments("/api/auth") || p.StartsWithSegments("/api/organizations") || p.StartsWithSegments("/api/announcements")
        || p.StartsWithSegments("/api/support");

    private static Task Refuse(HttpContext ctx, int status, string code, string message)
    {
        ctx.Response.StatusCode = status;
        return ctx.Response.WriteAsJsonAsync(new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Status = status, Title = message, Detail = message, Extensions = { ["code"] = code },
        });
    }
}
