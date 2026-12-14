using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Accounts;

public enum MfaResult { Ok, Invalid, Locked }

/// <param name="JustLocked">True on the attempt that tripped the lockout (so the caller can audit it once).</param>
public readonly record struct MfaOutcome(MfaResult Result, bool JustLocked = false);

/// <summary>
/// Second-factor logic: TOTP secrets (encrypted at rest), code verification with replay protection and a lockout, and
/// single-use recovery codes. Counters are updated with atomic SQL so parallel guesses cannot beat the limit.
/// </summary>
public sealed class MfaService(AppDbContext db, IDataProtectionProvider dataProtection, IOptions<AccountOptions> options)
{
    private const string RecoveryAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789"; // no I, L, O, 0, 1
    private const int RecoveryCodeLength = 10;
    public const int RecoveryCodeCount = 10;

    private IDataProtector Protector => dataProtection.CreateProtector("NexGuard.Mfa.Secret.v1");

    public string Protect(string secret) => Protector.Protect(secret);

    /// <summary>Checks an authenticator code, or (any other format) a recovery code. Wrong answers count toward a lockout.</summary>
    public async Task<MfaOutcome> VerifyAsync(User user, string code, CancellationToken ct)
    {
        var o = options.Value;
        var now = DateTime.UtcNow;
        if (user.MfaLockedUntil > now) return new MfaOutcome(MfaResult.Locked);

        code = code.Trim();
        var ok = false;
        if (code.Length == Totp.Digits && user.MfaSecretProtected is { } protectedSecret)
        {
            if (Totp.Verify(Protector.Unprotect(protectedSecret), code, now) is { } step)
            {
                // Only a step newer than the last accepted one counts, so one code cannot be used twice.
                ok = await db.Users.Where(u => u.Id == user.Id && (u.MfaLastUsedStep == null || u.MfaLastUsedStep < step))
                    .ExecuteUpdateAsync(s => s.SetProperty(u => u.MfaLastUsedStep, step), ct) == 1;
            }
        }
        else if (code.Length > Totp.Digits)
        {
            var hash = HashRecoveryCode(code);
            ok = await db.MfaRecoveryCodes.Where(c => c.UserId == user.Id && c.CodeHash == hash && c.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.UsedAt, now), ct) == 1;
        }

        if (ok)
        {
            await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(
                s => s.SetProperty(u => u.MfaFailedAttempts, 0).SetProperty(u => u.MfaLockedUntil, (DateTime?)null), ct);
            return new MfaOutcome(MfaResult.Ok);
        }

        await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.MfaFailedAttempts, u => u.MfaFailedAttempts + 1), ct);
        var failures = await db.Users.AsNoTracking().Where(u => u.Id == user.Id).Select(u => u.MfaFailedAttempts).FirstAsync(ct);
        if (failures < o.MfaMaxFailedAttempts) return new MfaOutcome(MfaResult.Invalid);

        var until = now.AddMinutes(o.MfaLockoutMinutes);
        await db.Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(
            s => s.SetProperty(u => u.MfaFailedAttempts, 0).SetProperty(u => u.MfaLockedUntil, until), ct);
        return new MfaOutcome(MfaResult.Locked, JustLocked: true);
    }

    public string? UnprotectSecret(User user) => user.MfaSecretProtected is { } p ? Protector.Unprotect(p) : null;

    /// <summary>Replaces the user's recovery codes. The rows are added to the context (caller saves); the readable codes are returned once.</summary>
    public async Task<List<string>> ReplaceRecoveryCodesAsync(Guid userId, CancellationToken ct)
    {
        await db.MfaRecoveryCodes.Where(c => c.UserId == userId).ExecuteDeleteAsync(ct);
        var codes = new List<string>(RecoveryCodeCount);
        for (var i = 0; i < RecoveryCodeCount; i++)
        {
            var raw = new string(Enumerable.Range(0, RecoveryCodeLength).Select(_ => RecoveryAlphabet[RandomNumberGenerator.GetInt32(RecoveryAlphabet.Length)]).ToArray());
            db.MfaRecoveryCodes.Add(new MfaRecoveryCode { UserId = userId, CodeHash = HashRecoveryCode(raw) });
            codes.Add($"{raw[..5]}-{raw[5..]}");
        }
        return codes;
    }

    private static string HashRecoveryCode(string code) =>
        TokenService.Sha256Hex(new string(code.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant());
}
