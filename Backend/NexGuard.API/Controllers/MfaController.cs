using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Accounts;
using NexGuard.API.Contracts;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

/// <summary>Authenticator-app (TOTP) multi-factor authentication for the signed-in user.</summary>
[ApiController]
[Route("api/auth/mfa")]
[Authorize]
public sealed class MfaController(AppDbContext db, MfaService mfa, IAuditLog audit, IOptions<AccountOptions> account) : ControllerBase
{
    /// <summary>Starts enrolment: stores a new (not yet active) secret and returns it for the authenticator app. Calling again replaces it.</summary>
    [HttpPost("setup")]
    public async Task<ActionResult<MfaSetupResponse>> Setup(CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == User.UserId(), ct);
        if (user is null) return Unauthorized();
        if (user.MfaEnabledAt is not null) return Conflict(Problem(409, "Multi-factor authentication is already on. Turn it off first to set it up again."));

        var secret = Totp.NewSecret();
        user.MfaSecretProtected = mfa.Protect(secret);
        await db.SaveChangesAsync(ct);
        return new MfaSetupResponse(secret, Totp.OtpAuthUri(account.Value.MfaIssuer, user.Email, secret));
    }

    /// <summary>Turns MFA on once the user proves the app produces valid codes, and returns the one-time recovery codes.</summary>
    [HttpPost("enable")]
    public async Task<ActionResult<MfaEnableResponse>> Enable(MfaEnableRequest req, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == User.UserId(), ct);
        if (user is null) return Unauthorized();
        if (user.MfaEnabledAt is not null) return Conflict(Problem(409, "Multi-factor authentication is already on."));
        if (mfa.UnprotectSecret(user) is not { } secret) return BadRequest(Problem(400, "Start setup first."));

        if (Totp.Verify(secret, req.Code.Trim(), DateTime.UtcNow) is not { } step)
            return BadRequest(Problem(400, "That code is not valid. Check the code in your app and try again."));

        user.MfaEnabledAt = DateTime.UtcNow;
        user.MfaLastUsedStep = step; // the code used to enrol cannot be replayed at the next sign-in
        user.MfaFailedAttempts = 0;
        user.MfaLockedUntil = null;
        var codes = await mfa.ReplaceRecoveryCodesAsync(user.Id, ct);
        await audit.RecordForUserAsync(user, AuditActions.MfaEnabled, null, ct);
        await db.SaveChangesAsync(ct);
        return new MfaEnableResponse(codes);
    }

    /// <summary>Turns MFA off. Needs both the password and a current code (or recovery code), so a stolen session cannot remove it.</summary>
    [HttpPost("disable")]
    public async Task<IActionResult> Disable(MfaDisableRequest req, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == User.UserId(), ct);
        if (user is null) return Unauthorized();
        if (user.MfaEnabledAt is null) return NoContent();
        if (!BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash))
            return BadRequest(Problem(400, "Your password is not correct."));

        var outcome = await mfa.VerifyAsync(user, req.Code, ct);
        if (outcome.JustLocked)
        {
            await audit.RecordForUserAsync(user, AuditActions.MfaLocked, "Too many wrong codes while turning MFA off", ct);
            await db.SaveChangesAsync(ct);
        }
        if (outcome.Result == MfaResult.Locked) return BadRequest(Problem(400, "Too many incorrect codes. Try again later."));
        if (outcome.Result != MfaResult.Ok) return BadRequest(Problem(400, "That code is not valid."));

        user.MfaEnabledAt = null;
        user.MfaSecretProtected = null;
        user.MfaLastUsedStep = null;
        await db.MfaRecoveryCodes.Where(c => c.UserId == user.Id).ExecuteDeleteAsync(ct);
        await audit.RecordForUserAsync(user, AuditActions.MfaDisabled, null, ct);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static ProblemDetails Problem(int status, string title) => new() { Status = status, Title = title };
}
