using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Email;

/// <summary>
/// One delivery cycle over the outbox. Runs in a transaction holding a Postgres advisory lock so several API instances
/// never send the same message twice. With SMTP not configured nothing is sent and nothing is lost: messages stay Pending
/// (and do not use up attempts) until credentials are added.
/// </summary>
public sealed class EmailProcessor(AppDbContext db, IEmailTransport transport, IOptionsMonitor<EmailOptions> options, ILogger<EmailProcessor> log)
{
    private const int BatchSize = 20;
    /// <summary>Arbitrary constant identifying this lock in pg_advisory_xact_lock.</summary>
    private const long LockKey = 0x4E45584D4F4E02;

    /// <summary>Returns the number of messages sent in this cycle.</summary>
    public async Task<int> RunCycleAsync(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = (await db.Database.SqlQueryRaw<bool>("select pg_try_advisory_xact_lock({0}) as \"Value\"", LockKey).ToListAsync(ct)).Single();
        if (!locked) return 0;

        var now = DateTime.UtcNow;
        await db.EmailMessages.Where(m => m.Status == EmailStatus.Pending && m.ExpiresAt != null && m.ExpiresAt <= now)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Status, EmailStatus.Failed)
                .SetProperty(m => m.LastError, "Expired before it could be sent.")
                .SetProperty(m => m.HtmlBody, "")
                .SetProperty(m => m.TextBody, ""), ct);

        var sent = 0;
        if (transport.IsConfigured)
        {
            var maxAttempts = Math.Max(1, options.CurrentValue.MaxAttempts);
            var batch = await db.EmailMessages
                .Where(m => m.Status == EmailStatus.Pending && m.NextAttemptAt <= now)
                .OrderBy(m => m.CreatedAt).Take(BatchSize).ToListAsync(ct);

            foreach (var m in batch)
            {
                try
                {
                    await transport.SendAsync(m, ct);
                    m.Status = EmailStatus.Sent;
                    m.SentAt = DateTime.UtcNow;
                    m.LastError = null;
                    m.HtmlBody = m.TextBody = ""; // the body can hold a one-time link; do not keep it
                    sent++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    m.Attempts++;
                    m.LastError = Truncate($"{ex.GetType().Name}: {ex.Message}", 500);
                    if (m.Attempts >= maxAttempts)
                    {
                        m.Status = EmailStatus.Failed;
                        m.HtmlBody = m.TextBody = "";
                    }
                    else m.NextAttemptAt = DateTime.UtcNow.AddSeconds(Math.Min(3600, 30 * Math.Pow(2, m.Attempts - 1)));
                    log.LogWarning(ex, "Sending email {EmailId} failed (attempt {Attempt}/{Max})", m.Id, m.Attempts, maxAttempts);
                }
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return sent;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}
