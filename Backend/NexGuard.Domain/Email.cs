namespace NexGuard.Domain;

public enum EmailStatus { Pending, Sent, Failed }

/// <summary>
/// Outbox row for one outgoing email. Callers add it in the same transaction as their business change; the background
/// worker delivers it over SMTP once SMTP is configured. Bodies are cleared after delivery (they can hold one-time links).
/// </summary>
public class EmailMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string ToAddress { get; set; } = "";
    public string? ToName { get; set; }
    public string Subject { get; set; } = "";
    public string HtmlBody { get; set; } = "";
    public string TextBody { get; set; } = "";
    public EmailStatus Status { get; set; } = EmailStatus.Pending;
    public int Attempts { get; set; }
    public string? LastError { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
    /// <summary>After this moment the message is no longer worth sending (e.g. its link has expired).</summary>
    public DateTime? ExpiresAt { get; set; }
    public DateTime? SentAt { get; set; }
}

/// <summary>One-time email-verification token. Only the SHA-256 hash is stored.</summary>
public class EmailVerificationToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}

/// <summary>One-time password-reset token. Only the SHA-256 hash is stored.</summary>
public class PasswordResetToken
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string TokenHash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
}
