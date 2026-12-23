using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Alerting;

/// <summary>
/// One evaluation cycle: evaluates every enabled rule, records state transitions (event + incident), then delivers
/// pending notifications. The whole cycle runs in one transaction holding a Postgres advisory lock, so with several
/// API instances only one evaluates at a time and no event is delivered twice by concurrent instances.
/// </summary>
public sealed partial class AlertEvaluator(AppDbContext db, WebhookSender sender, Email.IEmailService email, ILogger<AlertEvaluator> log)
{
    public const int MaxAttempts = 5;
    private const int MaxDeliveriesPerCycle = 50;
    private const int DeliveryParallelism = 8;
    /// <summary>Arbitrary constant identifying this lock in pg_advisory_xact_lock.</summary>
    private const long LockKey = 0x4E45584D4F4E01;

    [GeneratedRegex(@"[\\%_]")]
    private static partial Regex LikeSpecials();

    /// <summary>Returns false when another instance holds the lock and nothing was evaluated.</summary>
    public async Task<bool> RunCycleAsync(CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = (await db.Database.SqlQueryRaw<bool>("select pg_try_advisory_xact_lock({0}) as \"Value\"", LockKey).ToListAsync(ct)).Single();
        if (!locked) return false;

        var now = DateTime.UtcNow;
        foreach (var rule in await db.AlertRules.Where(r => r.Enabled).ToListAsync(ct))
        {
            try { await EvaluateAsync(rule, now, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Recorded on the rule (shown in the UI) and logged; the rule keeps its previous state.
                var msg = $"{ex.GetType().Name}: {ex.Message}";
                rule.LastError = msg[..Math.Min(500, msg.Length)];
                rule.LastEvaluatedAt = now;
                log.LogError(ex, "Evaluating alert rule {RuleId} failed", rule.Id);
            }
        }
        await db.SaveChangesAsync(ct);

        await EscalateAsync(now, ct);
        await db.SaveChangesAsync(ct);

        await DeliverPendingAsync(ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    // ---------- evaluation ----------

    private async Task EvaluateAsync(AlertRule rule, DateTime now, CancellationToken ct)
    {
        var from = now.AddMinutes(-rule.WindowMinutes);
        var value = await ComputeValueAsync(rule, from, now, ct);
        if (value is not null && rule.Comparison == AlertComparison.AboveBaseline) value = await PercentAboveUsualAsync(rule, value.Value, from, ct);
        rule.LastEvaluatedAt = now;
        rule.LastValue = value;
        rule.LastError = null;
        if (value is null) return; // no data in the window: state is left as it is

        var breach = Compare(value.Value, rule.Comparison, rule.Threshold);
        if (breach && rule.State == AlertState.Ok) await FireAsync(rule, value.Value, now, ct);
        else if (!breach && rule.State == AlertState.Firing) await ResolveAsync(rule, value.Value, now, ct);
    }

    internal static bool Compare(double value, AlertComparison c, double threshold) => c switch
    {
        AlertComparison.GreaterThan => value > threshold,
        AlertComparison.GreaterOrEqual => value >= threshold,
        AlertComparison.LessThan => value < threshold,
        AlertComparison.AboveBaseline => value > threshold,
        _ => throw new ArgumentOutOfRangeException(nameof(c), c, "Unknown comparison."),
    };

    private const int BaselineWindows = 24;

    /// <summary>How far the value is above the usual level of the 24 windows before this one.</summary>
    private async Task<double?> PercentAboveUsualAsync(AlertRule rule, double current, DateTime from, CancellationToken ct)
    {
        var usual = await ComputeValueAsync(rule, from.AddMinutes(-rule.WindowMinutes * BaselineWindows), from, ct);
        if (rule.Signal is AlertSignal.LogCount or AlertSignal.TraceErrors)
        {
            // Counts over 24 windows become a per-window average; below one, a single event would look like a huge jump.
            var perWindow = Math.Max(1, (usual ?? 0) / BaselineWindows);
            return (current - perWindow) / perWindow * 100;
        }
        return usual is > 0 ? (current - usual.Value) / usual.Value * 100 : null;
    }

    private async Task<double?> ComputeValueAsync(AlertRule rule, DateTime from, DateTime to, CancellationToken ct)
    {
        var org = rule.OrganizationId; // every query below is scoped to the rule's organization
        var app = rule.ApplicationId;

        switch (rule.Signal)
        {
            case AlertSignal.LogCount:
            {
                var q = db.Logs.Where(l => l.OrganizationId == org && l.Timestamp >= from && l.Timestamp <= to);
                if (app is not null) q = q.Where(l => l.ApplicationId == app);
                if (rule.MinLogLevel is { } min) q = q.Where(l => l.Level >= min);
                if (!string.IsNullOrWhiteSpace(rule.SearchText))
                    q = q.Where(l => EF.Functions.ILike(l.Message, "%" + LikeSpecials().Replace(rule.SearchText!, @"\$0") + "%", "\\"));
                return await q.CountAsync(ct);
            }
            case AlertSignal.TraceErrors:
            {
                var q = db.Spans.Where(s => s.OrganizationId == org && s.StartTime >= from && s.StartTime <= to && s.StatusCode == 2);
                if (app is not null) q = q.Where(s => s.ApplicationId == app);
                return await q.Select(s => s.TraceId).Distinct().CountAsync(ct);
            }
            case AlertSignal.Metric:
            {
                var q = db.MetricPoints.Where(p => p.OrganizationId == org && p.Name == rule.MetricName && p.Timestamp >= from && p.Timestamp <= to);
                if (app is not null) q = q.Where(p => p.ApplicationId == app);
                return await Aggregate(q.Select(p => p.Value), rule.Aggregation, ct);
            }
            case AlertSignal.TraceLatency:
            {
                var q = db.Spans.Where(s => s.OrganizationId == org && s.StartTime >= from && s.StartTime <= to && s.ParentSpanId == null);
                if (app is not null) q = q.Where(s => s.ApplicationId == app);
                return await Aggregate(q.Select(s => s.DurationMs), rule.Aggregation, ct);
            }
            case AlertSignal.HostMetric:
            {
                var q = db.InfraSamples.Where(s => s.OrganizationId == org && s.Timestamp >= from && s.Timestamp <= to);
                if (app is not null) q = q.Where(s => db.InfraHosts.Any(h => h.Id == s.HostId && h.ApplicationId == app));
                IQueryable<double> values = rule.MetricName switch
                {
                    "cpu" => q.Select(s => s.CpuPercent),
                    "memory" => q.Select(s => s.MemoryPercent),
                    "swap" => q.Select(s => s.SwapPercent),
                    "disk" => q.Select(s => s.DiskMaxPercent),
                    "load" => q.Where(s => s.Load1 != null).Select(s => s.Load1!.Value),
                    _ => throw new InvalidOperationException($"Unknown host metric '{rule.MetricName}'."),
                };
                return await Aggregate(values, rule.Aggregation, ct);
            }
            case AlertSignal.HostsDown:
            {
                // A host counts as down when its last report is older than the window. Always has a value (0 = all reporting), so
                // the rule can resolve; hosts that never reported anything older than the window are not counted.
                var q = db.InfraHosts.Where(h => h.OrganizationId == org && h.LastSeenAt < from && h.FirstSeenAt < from);
                if (app is not null) q = q.Where(h => h.ApplicationId == app);
                return await q.CountAsync(ct);
            }
            case AlertSignal.SecurityEvents:
            {
                var atLeast = Enum.Parse<SecuritySeverity>(rule.MetricName!);
                var severities = Enum.GetValues<SecuritySeverity>().Where(s => s >= atLeast).ToList();
                var q = db.SecurityEvents.Where(e => e.OrganizationId == org && e.LastSeen >= from && e.Status == SecurityEventStatus.Open && severities.Contains(e.Severity));
                if (app is not null) q = q.Where(e => e.ApplicationId == app);
                return await q.CountAsync(ct);
            }
            case AlertSignal.MonitorsDown:
                return await db.Monitors.CountAsync(m => m.OrganizationId == org && m.Enabled && m.Status == MonitorStatus.Down, ct);
            case AlertSignal.CertificateExpiry:
            {
                var soonest = await db.Monitors.Where(m => m.OrganizationId == org && m.Enabled && m.CertExpiresAt != null).MinAsync(m => m.CertExpiresAt, ct);
                return soonest is null ? null : Math.Floor((soonest.Value - to).TotalDays);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(rule), rule.Signal, "Unknown alert signal.");
        }
    }

    /// <summary>One round trip; null when there are no rows.</summary>
    private static async Task<double?> Aggregate(IQueryable<double> values, MetricAggregation agg, CancellationToken ct)
    {
        var r = await values.GroupBy(_ => 1).Select(g => new
        {
            N = g.Count(), Avg = g.Average(), Sum = g.Sum(), Min = g.Min(), Max = g.Max(),
        }).FirstOrDefaultAsync(ct);
        if (r is null) return null;
        return agg switch
        {
            MetricAggregation.Avg => r.Avg,
            MetricAggregation.Sum => r.Sum,
            MetricAggregation.Min => r.Min,
            MetricAggregation.Max => r.Max,
            MetricAggregation.Count => r.N,
            _ => throw new ArgumentOutOfRangeException(nameof(agg), agg, "Unknown aggregation."),
        };
    }

    // ---------- transitions ----------

    private async Task FireAsync(AlertRule rule, double value, DateTime now, CancellationToken ct)
    {
        rule.State = AlertState.Firing;
        rule.StateSince = now;

        var incident = await db.Incidents.FirstOrDefaultAsync(i => i.RuleId == rule.Id && i.Status != IncidentStatus.Resolved && i.Status != IncidentStatus.Closed, ct);
        if (incident is null)
        {
            incident = new Incident { OrganizationId = rule.OrganizationId, RuleId = rule.Id, Title = rule.Name, Severity = rule.Severity, StartedAt = now };
            db.Incidents.Add(incident);
        }
        var fired = NewEvent(rule, AlertEventKind.Fired, value, now, incident.Id);
        if (rule.RepeatSuppressMinutes > 0)
        {
            var since = now.AddMinutes(-rule.RepeatSuppressMinutes);
            if (await db.AlertEvents.AnyAsync(e => e.RuleId == rule.Id && e.Kind == AlertEventKind.Fired && e.DeliveryStatus != DeliveryStatus.Suppressed && e.Timestamp >= since, ct))
                fired.DeliveryStatus = DeliveryStatus.Suppressed;
        }
        db.AlertEvents.Add(fired);
        log.LogInformation("Alert rule {RuleId} fired (value {Value})", rule.Id, value);
    }

    private async Task ResolveAsync(AlertRule rule, double value, DateTime now, CancellationToken ct)
    {
        rule.State = AlertState.Ok;
        rule.StateSince = now;

        var open = await db.Incidents.Where(i => i.RuleId == rule.Id && i.Status != IncidentStatus.Resolved && i.Status != IncidentStatus.Closed).ToListAsync(ct);
        foreach (var i in open) { i.Status = IncidentStatus.Resolved; i.ResolvedAt = now; }
        var resolved = NewEvent(rule, AlertEventKind.Resolved, value, now, open.FirstOrDefault()?.Id);
        // Nobody was told it fired, so nobody needs to hear that it recovered.
        var lastFired = await db.AlertEvents.Where(e => e.RuleId == rule.Id && e.Kind == AlertEventKind.Fired).OrderByDescending(e => e.Id).FirstOrDefaultAsync(ct);
        if (lastFired?.DeliveryStatus == DeliveryStatus.Suppressed) resolved.DeliveryStatus = DeliveryStatus.Suppressed;
        db.AlertEvents.Add(resolved);
        log.LogInformation("Alert rule {RuleId} resolved (value {Value})", rule.Id, value);
    }

    private static AlertEvent NewEvent(AlertRule rule, AlertEventKind kind, double value, DateTime now, Guid? incidentId) => new()
    {
        OrganizationId = rule.OrganizationId,
        RuleId = rule.Id,
        RuleName = rule.Name,
        Kind = kind,
        Severity = rule.Severity,
        Value = value,
        Threshold = rule.Threshold,
        Message = Describe(rule, value),
        IncidentId = incidentId,
        Timestamp = now,
        ChannelIds = [.. rule.ChannelIds],
        DeliveryStatus = rule.ChannelIds.Count == 0 ? DeliveryStatus.NoChannels : DeliveryStatus.Pending,
    };

    public static string Describe(AlertRule r, double value)
    {
        var what = r.Signal switch
        {
            AlertSignal.LogCount => $"Log count{(r.MinLogLevel is { } l ? $" ({l}+)" : "")}{(string.IsNullOrWhiteSpace(r.SearchText) ? "" : $" matching '{r.SearchText}'")}",
            AlertSignal.Metric => $"{r.Aggregation} of {r.MetricName}",
            AlertSignal.TraceErrors => "Traces with errors",
            AlertSignal.TraceLatency => $"{r.Aggregation} root span duration (ms)",
            AlertSignal.HostMetric => $"{r.Aggregation} host {r.MetricName} ({(r.MetricName == "load" ? "load average" : "%")})",
            AlertSignal.HostsDown => "Hosts not reporting",
            AlertSignal.MonitorsDown => "Monitors down",
            AlertSignal.CertificateExpiry => "Days until a certificate expires",
            AlertSignal.SecurityEvents => $"Security events ({r.MetricName}+)",
            _ => r.Signal.ToString(),
        };
        var n = (double x) => x.ToString("0.##", CultureInfo.InvariantCulture);
        if (r.Comparison == AlertComparison.AboveBaseline)
            return $"{what} is {n(value)}% above usual (alert when more than {n(r.Threshold)}% above) over the last {r.WindowMinutes} min";
        var op = r.Comparison switch { AlertComparison.GreaterThan => ">", AlertComparison.GreaterOrEqual => ">=", _ => "<" };
        return $"{what} = {n(value)} (alert when {op} {n(r.Threshold)}) over the last {r.WindowMinutes} min";
    }

    /// <summary>An incident nobody has picked up in time is sent once to the rule's escalation channels.</summary>
    private async Task EscalateAsync(DateTime now, CancellationToken ct)
    {
        var rules = await db.AlertRules.Where(r => r.Enabled && r.EscalateAfterMinutes > 0).ToListAsync(ct);
        foreach (var rule in rules.Where(r => r.EscalationChannelIds.Count > 0))
        {
            var before = now.AddMinutes(-rule.EscalateAfterMinutes);
            foreach (var i in await db.Incidents.Where(i => i.RuleId == rule.Id && i.Status == IncidentStatus.Open && i.EscalatedAt == null && i.StartedAt <= before).ToListAsync(ct))
            {
                i.EscalatedAt = now;
                var ev = NewEvent(rule, AlertEventKind.Escalated, rule.LastValue ?? 0, now, i.Id);
                ev.Message = $"Not acknowledged after {rule.EscalateAfterMinutes} min: {i.Title}";
                ev.ChannelIds = [.. rule.EscalationChannelIds];
                ev.DeliveryStatus = DeliveryStatus.Pending;
                db.AlertEvents.Add(ev);
            }
        }
    }

    // ---------- delivery ----------

    private sealed record Attempt(AlertEvent Event, NotificationChannel Channel);
    private sealed record Outcome(AlertEvent Event, Guid ChannelId, string? Error);

    private async Task DeliverPendingAsync(CancellationToken ct)
    {
        var events = await db.AlertEvents.Where(e => e.DeliveryStatus == DeliveryStatus.Pending)
            .OrderBy(e => e.Id).Take(MaxDeliveriesPerCycle).ToListAsync(ct);
        if (events.Count == 0) return;

        var channelIds = events.SelectMany(e => e.ChannelIds).Distinct().ToList();
        var channels = await db.NotificationChannels.Where(c => channelIds.Contains(c.Id)).ToListAsync(ct);

        // A channel only counts for an event of the same organization.
        var attempts = new List<Attempt>();
        var skipped = new Dictionary<AlertEvent, List<Guid>>();
        foreach (var e in events)
            foreach (var id in e.ChannelIds.Except(e.DeliveredChannelIds))
            {
                var ch = channels.FirstOrDefault(c => c.Id == id && c.OrganizationId == e.OrganizationId);
                if (ch is null) { (skipped.TryGetValue(e, out var l) ? l : skipped[e] = []).Add(id); }
                else attempts.Add(new Attempt(e, ch));
            }

        var outcomes = new System.Collections.Concurrent.ConcurrentBag<Outcome>();
        // Email goes into the outbox of this same transaction (one DbContext, so one at a time); the email worker sends it.
        foreach (var a in attempts.Where(a => a.Channel.Type == ChannelType.Email))
        {
            var queued = await EmailChannel.EnqueueAsync(db, email, sender, a.Channel, $"[{a.Event.Kind}] {a.Event.RuleName}", a.Event.Message, ct);
            outcomes.Add(new Outcome(a.Event, a.Channel.Id, queued > 0 ? null : $"{a.Channel.Name}: none of its recipients is still a member."));
        }

        await Parallel.ForEachAsync(attempts.Where(a => a.Channel.Type != ChannelType.Email), new ParallelOptions { MaxDegreeOfParallelism = DeliveryParallelism, CancellationToken = ct }, async (a, token) =>
        {
            try { await sender.SendAsync(a.Channel, a.Event, token); outcomes.Add(new Outcome(a.Event, a.Channel.Id, null)); }
            catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
            {
                // Failures are recorded on the event and retried next cycle; the message never contains the URL.
                outcomes.Add(new Outcome(a.Event, a.Channel.Id, $"{a.Channel.Name}: {ex.GetType().Name}: {ex.Message}"));
            }
        });

        foreach (var e in events)
        {
            var delivered = e.DeliveredChannelIds.Concat(outcomes.Where(o => o.Event == e && o.Error is null).Select(o => o.ChannelId))
                .Concat(skipped.GetValueOrDefault(e) ?? []).Distinct().ToList(); // deleted channels count as done: nothing left to deliver to
            var errors = outcomes.Where(o => o.Event == e && o.Error is not null).Select(o => o.Error!).ToList();
            e.DeliveredChannelIds = delivered;
            if (e.ChannelIds.All(delivered.Contains)) { e.DeliveryStatus = DeliveryStatus.Delivered; e.DeliveryError = null; continue; }

            e.Attempts++;
            var text = string.Join("; ", errors);
            e.DeliveryError = text[..Math.Min(1000, text.Length)];
            if (e.Attempts >= MaxAttempts)
            {
                e.DeliveryStatus = DeliveryStatus.Failed;
                log.LogWarning("Alert event {EventId} could not be delivered after {Attempts} attempts: {Error}", e.Id, e.Attempts, e.DeliveryError);
            }
        }
    }
}
