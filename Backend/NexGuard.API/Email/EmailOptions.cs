namespace NexGuard.API.Email;

public enum SmtpSecurity
{
    /// <summary>Pick from the port: 465 = implicit TLS, anything else = STARTTLS when the server offers it.</summary>
    Auto,
    /// <summary>Connect in plain text, then upgrade with STARTTLS (required; fails if the server cannot).</summary>
    StartTls,
    /// <summary>TLS from the first byte (usually port 465).</summary>
    SslOnConnect,
    /// <summary>No encryption. Only for a local test inbox such as MailHog/Mailpit.</summary>
    None,
}

public sealed class SmtpOptions
{
    public string? Host { get; set; }
    public int Port { get; set; } = 587;
    public SmtpSecurity Security { get; set; } = SmtpSecurity.Auto;
    /// <summary>Leave empty for servers that need no login.</summary>
    public string? Username { get; set; }
    /// <summary>Never commit this. Use the environment (Email__Smtp__Password), user-secrets or your secret store.</summary>
    public string? Password { get; set; }
    public string? FromAddress { get; set; }
    public string FromName { get; set; } = "NexGuard";
    public int TimeoutSeconds { get; set; } = 15;

    /// <summary>Email is only sent once a host and a sender address exist; until then messages wait in the outbox.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(FromAddress);
}

public sealed class EmailOptions
{
    public const string Section = "Email";

    /// <summary>Runs the background sender. Off = messages are queued but never delivered by this instance.</summary>
    public bool Enabled { get; set; } = true;
    public int IntervalSeconds { get; set; } = 10;
    /// <summary>A message that fails this many times is marked Failed and not retried.</summary>
    public int MaxAttempts { get; set; } = 8;
    /// <summary>How long an emailed verification link stays valid.</summary>
    public int VerificationMinutes { get; set; } = 1440;
    public SmtpOptions Smtp { get; set; } = new();
}
