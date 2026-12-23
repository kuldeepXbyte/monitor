namespace dSecure.Domain;

// All enums below are persisted as text: renaming a member breaks rows already stored.

public enum AlertSignal
{
    /// <summary>Number of log entries in the window (optionally filtered by minimum level and text).</summary>
    LogCount,
    /// <summary>Aggregate (<see cref="MetricAggregation"/>) of one metric over the window.</summary>
    Metric,
    /// <summary>Number of distinct traces containing an error span in the window.</summary>
    TraceErrors,
    /// <summary>Average or maximum duration (ms) of root spans in the window.</summary>
    TraceLatency,
    /// <summary>Aggregate of one host reading (<c>MetricName</c>: cpu, memory, swap, disk, load) over every reporting host in the window.</summary>
    HostMetric,
    /// <summary>Number of hosts that have stopped reporting for longer than the window.</summary>
    HostsDown,
    /// <summary>Number of open security events in the window of severity <c>MetricName</c> (Low, Medium, High, Critical) or worse.</summary>
    SecurityEvents,
    /// <summary>Number of uptime monitors that are down right now.</summary>
    MonitorsDown,
    /// <summary>Days until the soonest certificate expiry among HTTPS monitors.</summary>
    CertificateExpiry,
}

/// <summary>AboveBaseline: the threshold is how many percent above its recent usual level the value must be.</summary>
public enum AlertComparison { GreaterThan, GreaterOrEqual, LessThan, AboveBaseline }

public enum AlertSeverity { Info, Warning, Critical }

public enum AlertState { Ok, Firing }

public enum AlertEventKind { Fired, Resolved, Escalated }

public enum DeliveryStatus
{
    /// <summary>Not yet (fully) delivered; the evaluator retries each cycle until <c>MaxAttempts</c>.</summary>
    Pending,
    Delivered,
    /// <summary>Gave up after the maximum number of attempts; see <see cref="AlertEvent.DeliveryError"/>.</summary>
    Failed,
    /// <summary>The rule had no (remaining) channels to notify.</summary>
    NoChannels,
    /// <summary>Not sent because the rule notified recently (<see cref="AlertRule.RepeatSuppressMinutes"/>).</summary>
    Suppressed,
}

public enum ChannelType { Webhook, Slack, Teams, Email }

public enum IncidentStatus { Open, Acknowledged, Investigating, Resolved, Closed }

public class NotificationChannel
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = "";
    public ChannelType Type { get; set; }
    /// <summary>The destination URL encrypted with ASP.NET Data Protection. Never returned by the API.</summary>
    public string ProtectedUrl { get; set; } = "";
    /// <summary>Host only (non-secret), so users can tell channels apart in the UI.</summary>
    public string UrlHint { get; set; } = "";
    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class AlertRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    /// <summary>Null = all applications in the organization.</summary>
    public Guid? ApplicationId { get; set; }
    public string Name { get; set; } = "";
    public AlertSignal Signal { get; set; }
    public AlertSeverity Severity { get; set; } = AlertSeverity.Warning;

    // Signal parameters (which apply depends on Signal).
    public string? MetricName { get; set; }
    public MetricAggregation Aggregation { get; set; } = MetricAggregation.Avg;
    public LogSeverity? MinLogLevel { get; set; }
    public string? SearchText { get; set; }

    public AlertComparison Comparison { get; set; } = AlertComparison.GreaterThan;
    public double Threshold { get; set; }
    public int WindowMinutes { get; set; } = 5;
    public bool Enabled { get; set; } = true;
    public List<Guid> ChannelIds { get; set; } = [];
    /// <summary>After a notification, stay quiet about this rule for this long. 0 = always notify.</summary>
    public int RepeatSuppressMinutes { get; set; }
    /// <summary>If its incident is still unacknowledged after this long, notify <see cref="EscalationChannelIds"/> once. 0 = never.</summary>
    public int EscalateAfterMinutes { get; set; }
    public List<Guid> EscalationChannelIds { get; set; } = [];

    // Evaluator state.
    public AlertState State { get; set; } = AlertState.Ok;
    public DateTime? StateSince { get; set; }
    public DateTime? LastEvaluatedAt { get; set; }
    /// <summary>Null when the window had no data (the rule then stays in its current state).</summary>
    public double? LastValue { get; set; }
    /// <summary>Set when the last evaluation failed; cleared by the next successful one.</summary>
    public string? LastError { get; set; }

    public Guid CreatedByUserId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>A state transition of a rule. Also the durable outbox for its notifications.</summary>
public class AlertEvent
{
    public long Id { get; set; }
    public Guid OrganizationId { get; set; }
    /// <summary>Null after the rule is deleted; <see cref="RuleName"/> keeps the history readable.</summary>
    public Guid? RuleId { get; set; }
    public string RuleName { get; set; } = "";
    public AlertEventKind Kind { get; set; }
    public AlertSeverity Severity { get; set; }
    public double Value { get; set; }
    public double Threshold { get; set; }
    public string Message { get; set; } = "";
    public Guid? IncidentId { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;

    public List<Guid> ChannelIds { get; set; } = [];
    public List<Guid> DeliveredChannelIds { get; set; } = [];
    public DeliveryStatus DeliveryStatus { get; set; } = DeliveryStatus.Pending;
    public int Attempts { get; set; }
    public string? DeliveryError { get; set; }
}

public class Incident
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid OrganizationId { get; set; }
    public Guid? RuleId { get; set; }
    public string Title { get; set; } = "";
    public AlertSeverity Severity { get; set; }
    public IncidentStatus Status { get; set; } = IncidentStatus.Open;
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;
    public DateTime? AcknowledgedAt { get; set; }
    public Guid? AcknowledgedByUserId { get; set; }
    public DateTime? ResolvedAt { get; set; }
    /// <summary>Null when the incident resolved automatically because its rule recovered.</summary>
    public Guid? ResolvedByUserId { get; set; }
    public Guid? AssignedToUserId { get; set; }
    public DateTime? EscalatedAt { get; set; }
}
