using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Email;

/// <param name="ExpiresAt">If set and still unsent after this moment, the message is dropped (e.g. its link expired).</param>
public sealed record EmailRequest(string ToAddress, string? ToName, string Subject, string HtmlBody, string TextBody, DateTime? ExpiresAt = null);

/// <summary>
/// The one way any feature sends email. <see cref="Enqueue"/> only adds an outbox row to the current
/// <see cref="AppDbContext"/>; the caller's <c>SaveChangesAsync</c> commits it atomically with its own change, and the
/// background <see cref="EmailWorker"/> delivers it over SMTP (now, or as soon as SMTP is configured).
/// </summary>
public interface IEmailService
{
    void Enqueue(EmailRequest request);
}

public sealed class EmailService(AppDbContext db, IEmailTransport transport, IHostEnvironment env, ILogger<EmailService> log) : IEmailService
{
    public void Enqueue(EmailRequest r)
    {
        db.EmailMessages.Add(new EmailMessage
        {
            ToAddress = r.ToAddress.Trim(),
            ToName = r.ToName,
            Subject = r.Subject.ReplaceLineEndings(" "), // no header injection through the subject
            HtmlBody = r.HtmlBody,
            TextBody = r.TextBody,
            ExpiresAt = r.ExpiresAt,
        });

        // Development convenience only: with no SMTP yet, show the message so the flow can still be completed by hand.
        if (env.IsDevelopment() && !transport.IsConfigured)
            log.LogWarning("SMTP is not configured; email to {To} stays queued. Dev-only preview:\n{Subject}\n{Body}", r.ToAddress, r.Subject, r.TextBody);
    }
}
