namespace dSecure.Domain;

/// <summary>A user-built page of widgets. Private to its owner unless <see cref="Shared"/> with the organization.</summary>
public class Dashboard
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid OwnerUserId { get; set; }
    public string Name { get; set; } = "";
    public bool Shared { get; set; }
    /// <summary>A JSON array of widget definitions; the data is fetched by the browser from the normal APIs.</summary>
    public string WidgetsJson { get; set; } = "[]";
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public enum ReportType { Performance, Infrastructure, Security, Incidents, Usage }

public enum ReportFrequency { Daily, Weekly, Monthly }

/// <summary>A report emailed to members on a schedule.</summary>
public class ReportSchedule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public ReportType Type { get; set; }
    public ReportFrequency Frequency { get; set; }
    /// <summary>Comma-separated member email addresses.</summary>
    public string Recipients { get; set; } = "";
    public DateTime NextRunAt { get; set; }
    public DateTime? LastRunAt { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public enum TicketCategory { Question, Problem, Billing }

public enum TicketStatus { Open, Answered, Closed }

public class SupportTicket
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid CreatedByUserId { get; set; }
    public string CreatedByEmail { get; set; } = "";
    public string Subject { get; set; } = "";
    public TicketCategory Category { get; set; }
    public TicketStatus Status { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class TicketMessage
{
    public long Id { get; set; }
    public Guid TicketId { get; set; }
    public Guid OrganizationId { get; set; }
    public string AuthorEmail { get; set; } = "";
    public bool FromStaff { get; set; }
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public enum InvoiceStatus { Unpaid, Paid, Void }

/// <summary>An invoice raised by the platform operator. Payment happens outside the application.</summary>
public class Invoice
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public string Number { get; set; } = "";
    public string Description { get; set; } = "";
    /// <summary>Before tax.</summary>
    public decimal Amount { get; set; }
    public decimal TaxPercent { get; set; }
    public string Currency { get; set; } = "USD";
    public InvoiceStatus Status { get; set; }
    public DateTime IssuedAt { get; set; } = DateTime.UtcNow;
    public DateTime DueAt { get; set; }
    public DateTime? PaidAt { get; set; }

    public decimal Total => Math.Round(Amount * (1 + TaxPercent / 100), 2);
}
