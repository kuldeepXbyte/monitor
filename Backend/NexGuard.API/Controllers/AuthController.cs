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

[ApiController]
[Route("api/auth")]
[EnableRateLimiting("auth")]
public sealed class AuthController(
    AppDbContext db, SessionService sessions, MfaService mfa, IAuditLog audit, IOptions<AppOptions> app, IOptions<EmailOptions> emailOptions,
    IEmailService email, IConfiguration config, IOptions<Billing.BillingOptions> billing, ILogger<AuthController> log) : ControllerBase
{
    private const string EmailNotVerifiedCode = "email_not_verified";
    private const string AccountDisabledCode = "account_disabled";
    private const string MfaRequiredCode = "mfa_required";
    private const string MfaInvalidCode = "mfa_invalid";
    private const string MfaLockedCode = "mfa_locked";
    private static readonly TimeSpan ResendCooldown = TimeSpan.FromSeconds(60);

    /// <summary>On by default. Off only for local development without SMTP: new users are then verified immediately.</summary>
    private bool RequireVerification => config.GetValue("Auth:RequireEmailVerification", true);
    // Used to make "unknown email" take as long as "wrong password".
    private static readonly string DummyHash = BCrypt.Net.BCrypt.HashPassword("not-a-real-password");

    [HttpPost("register")]
    [AllowAnonymous]
    public async Task<ActionResult<RegisterResponse>> Register(RegisterRequest req, CancellationToken ct)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        if (await db.Users.AnyAsync(u => u.Email == email, ct))
            return Conflict(Fail("An account with this email already exists.", StatusCodes.Status409Conflict));

        var org = new Organization { Name = req.OrganizationName.Trim(), Plan = PlanTier.Trial, PlanEndsAt = billing.Value.TrialEnd(DateTime.UtcNow) };
        var user = new User
        {
            Email = email,
            DisplayName = req.DisplayName.Trim(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(req.Password),
            EmailVerifiedAt = RequireVerification ? null : DateTime.UtcNow,
        };
        db.Organizations.Add(org);
        db.Users.Add(user);
        db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = org.Id, UserId = user.Id, Role = OrgRole.Owner });
        if (RequireVerification) AddVerificationEmail(user); // same transaction: no user without a verification email
        audit.Record(org.Id, AuditActions.Registered, "user", user.Id.ToString(), actor: new AuditActor(user.Id, user.Email));

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) // lost a race on the unique email index
        {
            return Conflict(Fail("An account with this email already exists.", StatusCodes.Status409Conflict));
        }

        log.LogInformation("User {UserId} registered with new organization {OrganizationId}", user.Id, org.Id);
        return Ok(new RegisterResponse(user.Email, RequireVerification));
    }

    /// <summary>Confirms ownership of the address. POST (not GET) so mail scanners that prefetch links cannot consume the token.</summary>
    [HttpPost("verify-email")]
    [AllowAnonymous]
    public async Task<IActionResult> VerifyEmail(VerifyEmailRequest req, CancellationToken ct)
    {
        var hash = TokenService.Sha256Hex(req.Token.Trim());
        var token = await db.EmailVerificationTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        var user = token is null ? null : await db.Users.FirstOrDefaultAsync(u => u.Id == token.UserId, ct);
        if (token is null || user is null)
            return BadRequest(Fail("This verification link is invalid or has expired.", StatusCodes.Status400BadRequest));

        // Opening the link twice (or a scanner doing it first) must not turn a success into an error.
        if (user.EmailVerifiedAt is not null) return NoContent();
        if (token.UsedAt is not null || token.ExpiresAt <= DateTime.UtcNow)
            return BadRequest(Fail("This verification link is invalid or has expired.", StatusCodes.Status400BadRequest));

        var now = DateTime.UtcNow;
        user.EmailVerifiedAt = now;
        token.UsedAt = now;
        await db.SaveChangesAsync(ct);
        log.LogInformation("User {UserId} verified their email", user.Id);
        return NoContent();
    }

    /// <summary>Always answers 202 so the endpoint cannot be used to find out which addresses have accounts.</summary>
    [HttpPost("resend-verification")]
    [AllowAnonymous]
    public async Task<IActionResult> ResendVerification(ResendVerificationRequest req, CancellationToken ct)
    {
        var address = req.Email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == address, ct);
        if (user is not null && user.EmailVerifiedAt is null && RequireVerification)
        {
            var since = DateTime.UtcNow - ResendCooldown;
            if (!await db.EmailVerificationTokens.AnyAsync(t => t.UserId == user.Id && t.CreatedAt > since, ct))
            {
                // Older links stop working so only the newest email is valid.
                await db.EmailVerificationTokens.Where(t => t.UserId == user.Id && t.UsedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, DateTime.UtcNow), ct);
                AddVerificationEmail(user);
                await db.SaveChangesAsync(ct);
            }
        }
        return Accepted();
    }

    [HttpPost("login")]
    [AllowAnonymous]
    public async Task<ActionResult<AuthResponse>> Login(LoginRequest req, CancellationToken ct)
    {
        var email = req.Email.Trim().ToLowerInvariant();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Email == email, ct);
        var ok = BCrypt.Net.BCrypt.Verify(req.Password, user?.PasswordHash ?? DummyHash);
        if (user is null || !ok)
            return Unauthorized(Fail("Invalid email or password.", StatusCodes.Status401Unauthorized));

        // Checked only after the password is right, so this cannot be used to probe which emails are registered.
        if (user.DisabledAt is not null)
            return StatusCode(StatusCodes.Status403Forbidden, WithProblemCode(Fail("This account has been disabled. Contact support.", StatusCodes.Status403Forbidden), AccountDisabledCode));
        if (RequireVerification && user.EmailVerifiedAt is null)
        {
            var problem = Fail("Please verify your email address before signing in. Check your inbox for the link.", StatusCodes.Status403Forbidden);
            problem.Extensions["code"] = EmailNotVerifiedCode;
            return StatusCode(StatusCodes.Status403Forbidden, problem);
        }

        if (user.MfaEnabledAt is not null)
        {
            if (string.IsNullOrWhiteSpace(req.MfaCode))
                return WithCode(Unauthorized, "Enter the code from your authenticator app.", MfaRequiredCode);
            var outcome = await mfa.VerifyAsync(user, req.MfaCode, ct);
            if (outcome.JustLocked)
            {
                await audit.RecordForUserAsync(user, AuditActions.MfaLocked, "Too many wrong codes at sign-in", ct);
                await db.SaveChangesAsync(ct);
            }
            if (outcome.Result == MfaResult.Locked)
                return WithCode(Unauthorized, "Too many incorrect codes. Try again later.", MfaLockedCode);
            if (outcome.Result != MfaResult.Ok)
                return WithCode(Unauthorized, "That code is not valid.", MfaInvalidCode);
        }

        var membership = await db.OrganizationMembers.Include(m => m.Organization)
            .Where(m => m.UserId == user.Id).OrderBy(m => m.JoinedAt).FirstOrDefaultAsync(ct);
        if (membership?.Organization is null)
            return Unauthorized(Fail("This account does not belong to an organization.", StatusCodes.Status401Unauthorized));

        audit.Record(membership.OrganizationId, AuditActions.Login, "user", user.Id.ToString(), actor: new AuditActor(user.Id, user.Email));
        return Ok(await sessions.IssueAsync(user, membership.Organization, membership.Role, Guid.NewGuid(), ct));
    }

    /// <summary>Exchanges the httpOnly refresh cookie for a new access token, rotating the refresh token.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    public async Task<ActionResult<AuthResponse>> Refresh(CancellationToken ct)
    {
        if (!Request.Cookies.TryGetValue(SessionService.RefreshCookie, out var raw) || string.IsNullOrEmpty(raw))
            return Unauthorized(Fail("No session.", StatusCodes.Status401Unauthorized));

        var hash = TokenService.Sha256Hex(raw);
        var stored = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, ct);
        if (stored is null) { sessions.ClearCookie(); return Unauthorized(Fail("Invalid session.", StatusCodes.Status401Unauthorized)); }

        if (stored.RevokedAt is not null)
        {
            // A rotated/revoked token was presented again: assume theft and kill the whole family.
            log.LogWarning("Refresh token reuse detected for user {UserId}, family {FamilyId}", stored.UserId, stored.FamilyId);
            await db.RefreshTokens.Where(t => t.FamilyId == stored.FamilyId && t.RevokedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTime.UtcNow), ct);
            sessions.ClearCookie();
            return Unauthorized(Fail("Invalid session.", StatusCodes.Status401Unauthorized));
        }
        if (stored.ExpiresAt <= DateTime.UtcNow) { sessions.ClearCookie(); return Unauthorized(Fail("Session expired.", StatusCodes.Status401Unauthorized)); }

        var membership = await db.OrganizationMembers.Include(m => m.Organization).Include(m => m.User)
            .FirstOrDefaultAsync(m => m.UserId == stored.UserId && m.OrganizationId == stored.OrganizationId, ct);
        if (membership?.User is null || membership.Organization is null || membership.User.DisabledAt is not null)
        {
            sessions.ClearCookie();
            return Unauthorized(Fail("Invalid session.", StatusCodes.Status401Unauthorized));
        }

        stored.RevokedAt = DateTime.UtcNow;
        return Ok(await sessions.IssueAsync(membership.User, membership.Organization, membership.Role, stored.FamilyId, ct));
    }

    [HttpPost("logout")]
    [AllowAnonymous]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        if (Request.Cookies.TryGetValue(SessionService.RefreshCookie, out var raw) && !string.IsNullOrEmpty(raw))
        {
            var hash = TokenService.Sha256Hex(raw);
            var familyId = await db.RefreshTokens.Where(t => t.TokenHash == hash).Select(t => (Guid?)t.FamilyId).FirstOrDefaultAsync(ct);
            if (familyId is not null)
                await db.RefreshTokens.Where(t => t.FamilyId == familyId && t.RevokedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, DateTime.UtcNow), ct);
        }
        sessions.ClearCookie();
        return NoContent();
    }

    [HttpGet("me")]
    [Authorize]
    [DisableRateLimiting]
    public async Task<ActionResult<UserDto>> Me(CancellationToken ct)
    {
        var m = await db.OrganizationMembers.Include(x => x.Organization).Include(x => x.User)
            .FirstOrDefaultAsync(x => x.UserId == User.UserId() && x.OrganizationId == User.OrgId(), ct);
        return m?.User is null || m.Organization is null
            ? Unauthorized()
            : Ok(SessionService.ToDto(m.User, m.Organization, m.Role) with { ImpersonatedBy = User.FindFirst(Claims.ImpersonatorEmail)?.Value });
    }

    /// <summary>Adds a fresh token and its email to the context; the caller saves them together with its own change.</summary>
    private void AddVerificationEmail(User user)
    {
        var (raw, hash) = TokenService.NewOpaqueToken();
        var expires = DateTime.UtcNow.AddMinutes(Math.Max(1, emailOptions.Value.VerificationMinutes));
        db.EmailVerificationTokens.Add(new EmailVerificationToken { UserId = user.Id, TokenHash = hash, ExpiresAt = expires });

        var link = app.Value.LinkTo("verify-email", raw);
        var (subject, html, text) = EmailTemplates.VerifyEmail(user.DisplayName, link, Math.Max(1, emailOptions.Value.VerificationMinutes));
        email.Enqueue(new EmailRequest(user.Email, user.DisplayName, subject, html, text, expires));
    }

    private ObjectResult WithCode(Func<object?, ObjectResult> result, string message, string code)
    {
        var problem = Fail(message, StatusCodes.Status401Unauthorized);
        problem.Extensions["code"] = code;
        return result(problem);
    }

    private static ProblemDetails WithProblemCode(ProblemDetails problem, string code)
    {
        problem.Extensions["code"] = code;
        return problem;
    }

    private ProblemDetails Fail(string detail, int status) => new() { Status = status, Title = detail, Detail = detail };
}
