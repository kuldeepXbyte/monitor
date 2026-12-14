using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Contracts;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Admin;

/// <summary>
/// Makes the database match <c>SuperAdmin:Email</c>: creates the account if it does not exist, flags it, and demotes anyone else.
/// Configuration is the only way to become a super admin, so a compromised customer account or API bug cannot grant it.
/// Idempotent: safe to run on every start. It never changes the password of an account that already exists.
/// </summary>
public static class SuperAdminSeeder
{
    public static async Task SeedAsync(IServiceProvider services, CancellationToken ct = default)
    {
        using var scope = services.CreateScope();
        var o = scope.ServiceProvider.GetRequiredService<IOptions<SuperAdminOptions>>().Value;
        var log = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("SuperAdminSeeder");
        if (string.IsNullOrWhiteSpace(o.Email)) { log.LogInformation("SuperAdmin:Email is not set: the admin portal has no operator."); return; }

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var email = o.Email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);

        if (user is null)
        {
            if (string.IsNullOrEmpty(o.Password) || o.Password.Length < Limits.MinPasswordLength)
            {
                log.LogWarning("SuperAdmin:Email is set but the account does not exist and SuperAdmin:Password is missing or shorter than {Min} characters. Not created.", Limits.MinPasswordLength);
                return;
            }
            var org = new Organization { Name = o.PlatformOrganizationName, IsPlatform = true, Plan = PlanTier.Internal };
            user = new User
            {
                Email = email,
                DisplayName = o.DisplayName,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(o.Password),
                EmailVerifiedAt = DateTime.UtcNow,
                IsSuperAdmin = true,
            };
            db.Organizations.Add(org);
            db.Users.Add(user);
            db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = org.Id, UserId = user.Id, Role = OrgRole.Owner });
            db.PlatformAudit.Add(new PlatformAuditEntry { Action = PlatformActions.AdminCreated, TargetType = "user", TargetId = user.Id.ToString(), Detail = $"{email} created from configuration" });
            log.LogInformation("Super admin account created for {Email}", email);
        }
        else if (!user.IsSuperAdmin)
        {
            user.IsSuperAdmin = true;
            db.PlatformAudit.Add(new PlatformAuditEntry { Action = PlatformActions.AdminPromoted, TargetType = "user", TargetId = user.Id.ToString(), Detail = $"{email} promoted from configuration" });
            log.LogInformation("Existing account {Email} promoted to super admin", email);
        }

        foreach (var other in await db.Users.Where(u => u.IsSuperAdmin && u.Id != user.Id).ToListAsync(ct))
        {
            other.IsSuperAdmin = false;
            db.PlatformAudit.Add(new PlatformAuditEntry { Action = PlatformActions.AdminDemoted, TargetType = "user", TargetId = other.Id.ToString(), Detail = $"{other.Email} is not the configured super admin" });
            log.LogWarning("Account {Email} demoted: it is not the configured super admin", other.Email);
        }
        await db.SaveChangesAsync(ct);
    }
}
