using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Accounts;
using NexGuard.API.Contracts;
using NexGuard.API.Email;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

/// <summary>Password recovery (emailed one-time link) and password change for a signed-in user.</summary>
[ApiController]
[Route("api/auth")]
public sealed class PasswordController(
    AppDbContext db, SessionService sessions, IAuditLog audit, IEmailService email, IOptions<AppOptions> app, IOptions<AccountOptions> account,
    ILogger<PasswordController> log) : ControllerBase
{
    private static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

    /// <summary>Always answers 202 so the endpoint cannot be used to find out which addresses have accounts.</summary>
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Forgot(ForgotPasswordRequest req, CancellationToken ct)
    {
        var address = req.Email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == address, ct);
        if (user is null) return Accepted();

        var since = DateTime.UtcNow - ResendCooldown;
        if (await db.PasswordResetTokens.AnyAsync(t => t.UserId == user.Id && t.CreatedAt > since, ct)) return Accepted();

        // Older links stop working so only the newest email is valid.
        await db.PasswordResetTokens.Where(t => t.UserId == user.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, DateTime.UtcNow), ct);

        var minutes = Math.Max(1, account.Value.PasswordResetMinutes);
        var (raw, hash) = TokenService.NewOpaqueToken();
        var expires = DateTime.UtcNow.AddMinutes(minutes);
        db.PasswordResetTokens.Add(new PasswordResetToken { UserId = user.Id, TokenHash = hash, ExpiresAt = expires });
        var (subject, html, text) = EmailTemplates.ResetPassword(user.DisplayName, app.Value.LinkTo("reset-password", raw), minutes);
        email.Enqueue(new EmailRequest(user.Email, user.DisplayName, subject, html, text, expires));
        await db.SaveChangesAsync(ct);
        return Accepted();
    }

    /// <summary>
    /// Sets a new password with the emailed token, then ends every session of that user. Clicking the link also proves the
    /// inbox is theirs, so it verifies the address. MFA is not bypassed: the next sign-in still asks for the code.
    /// </summary>
    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth")]
    public async Task<IActionResult> Reset(ResetPasswordRequest req, CancellationToken ct)
    {
        var hash = TokenService.Sha256Hex(req.Token.Trim());
        var token = await db.PasswordResetTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (token is null || token.UsedAt is not null || token.ExpiresAt <= DateTime.UtcNow)
            return BadRequest(Problem400("This reset link is invalid or has expired."));
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == token.UserId, ct);
        if (user is null) return BadRequest(Problem400("This reset link is invalid or has expired."));

        // Claim the token atomically so two simultaneous requests cannot both use it.
        var now = DateTime.UtcNow;
        if (await db.PasswordResetTokens.Where(t => t.Id == token.Id && t.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct) != 1)
            return BadRequest(Problem400("This reset link is invalid or has expired."));

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
        user.EmailVerifiedAt ??= now;
        await db.PasswordResetTokens.Where(t => t.UserId == user.Id && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);
        await sessions.RevokeAsync(user.Id, exceptFamily: null, organizationId: null, ct);
        await audit.RecordForUserAsync(user, AuditActions.PasswordReset, "Password reset by email link; all sessions ended", ct);
        await db.SaveChangesAsync(ct);
        log.LogInformation("User {UserId} reset their password", user.Id);
        return NoContent();
    }

    /// <summary>Changes the password of the signed-in user and ends all their other sessions.</summary>
    [HttpPost("change-password")]
    [Authorize]
    public async Task<IActionResult> Change(ChangePasswordRequest req, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == User.UserId(), ct);
        if (user is null) return Unauthorized();
        if (!BCrypt.Net.BCrypt.Verify(req.CurrentPassword, user.PasswordHash))
            return BadRequest(Problem400("Your current password is not correct."));

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.NewPassword);
        await sessions.RevokeAsync(user.Id, exceptFamily: await sessions.CurrentFamilyAsync(ct), organizationId: null, ct);
        await audit.RecordForUserAsync(user, AuditActions.PasswordChanged, "Other sessions ended", ct);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static ProblemDetails Problem400(string message) => new() { Status = StatusCodes.Status400BadRequest, Title = message };
}
