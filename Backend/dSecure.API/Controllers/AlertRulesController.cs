using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Accounts;
using dSecure.API.Contracts;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

[ApiController]
[Authorize]
public sealed class AlertRulesController(AppDbContext db, IAuditLog audit, ILogger<AlertRulesController> log) : ControllerBase
{
    private const int MaxRulesPerOrg = 100;

    [HttpGet("api/alert-rules")]
    public async Task<List<AlertRuleDto>> List(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var rows = await db.AlertRules.AsNoTracking().Where(r => r.OrganizationId == orgId).OrderBy(r => r.Name).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    [HttpGet("api/alert-rules/{id:guid}")]
    public async Task<ActionResult<AlertRuleDto>> Get(Guid id, CancellationToken ct)
    {
        var r = await db.AlertRules.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == User.OrgId(), ct);
        return r is null ? NotFound() : ToDto(r);
    }

    [HttpPost("api/alert-rules")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<AlertRuleDto>> Create(AlertRuleRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        if (await db.AlertRules.CountAsync(r => r.OrganizationId == orgId, ct) >= MaxRulesPerOrg)
            return Conflict(new ProblemDetails { Status = 409, Title = $"At most {MaxRulesPerOrg} alert rules per organization." });
        if (await Validate(req, orgId, ct) is { } problem) return problem;

        var rule = new AlertRule { OrganizationId = orgId, CreatedByUserId = User.UserId() };
        Apply(rule, req);
        db.AlertRules.Add(rule);
        audit.Record(orgId, AuditActions.AlertRuleCreated, "alertrule", rule.Id.ToString(), rule.Name);
        await db.SaveChangesAsync(ct);
        log.LogInformation("Alert rule {RuleId} created in organization {OrganizationId}", rule.Id, orgId);
        return CreatedAtAction(nameof(Get), new { id = rule.Id }, ToDto(rule));
    }

    [HttpPut("api/alert-rules/{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<AlertRuleDto>> Update(Guid id, AlertRuleRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var rule = await db.AlertRules.FirstOrDefaultAsync(r => r.Id == id && r.OrganizationId == orgId, ct);
        if (rule is null) return NotFound();
        if (await Validate(req, orgId, ct) is { } problem) return problem;

        Apply(rule, req);
        audit.Record(orgId, AuditActions.AlertRuleUpdated, "alertrule", id.ToString(), rule.Name);
        await db.SaveChangesAsync(ct);
        return ToDto(rule);
    }

    /// <summary>Deletes the rule and resolves its open incidents. Events and incidents are kept as history.</summary>
    [HttpDelete("api/alert-rules/{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var rule = await db.AlertRules.FirstOrDefaultAsync(r => r.Id == id && r.OrganizationId == orgId, ct);
        if (rule is null) return NotFound();

        var now = DateTime.UtcNow;
        foreach (var i in await db.Incidents.Where(i => i.RuleId == id && i.Status != IncidentStatus.Resolved && i.Status != IncidentStatus.Closed).ToListAsync(ct))
        { i.Status = IncidentStatus.Resolved; i.ResolvedAt = now; i.ResolvedByUserId = User.UserId(); }
        db.AlertRules.Remove(rule);
        audit.Record(orgId, AuditActions.AlertRuleDeleted, "alertrule", id.ToString(), rule.Name);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpGet("api/alert-events")]
    public async Task<PagedResult<AlertEventDto>> Events([FromQuery] Guid? ruleId, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        var orgId = User.OrgId();
        page = Math.Max(1, page); pageSize = Math.Clamp(pageSize, 1, 200);
        var q = db.AlertEvents.AsNoTracking().Where(e => e.OrganizationId == orgId);
        if (ruleId is not null) q = q.Where(e => e.RuleId == ruleId);
        var total = await q.LongCountAsync(ct);
        var rows = await q.OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<AlertEventDto>(rows.Select(e => new AlertEventDto(
            e.Id, e.RuleId, e.RuleName, e.Kind, e.Severity, e.Value, e.Threshold, e.Message, e.IncidentId,
            DateTime.SpecifyKind(e.Timestamp, DateTimeKind.Utc), e.DeliveryStatus, e.Attempts, e.DeliveryError)).ToList(), page, pageSize, total);
    }

    /// <summary>Cross-field validation plus ownership of every referenced id. Returns null when valid.</summary>
    private async Task<ActionResult?> Validate(AlertRuleRequest r, Guid orgId, CancellationToken ct)
    {
        ActionResult Bad(string m) => BadRequest(new ProblemDetails { Status = 400, Title = m });

        if (string.IsNullOrWhiteSpace(r.Name)) return Bad("Name is required.");
        if (!Enum.IsDefined(r.Signal) || !Enum.IsDefined(r.Severity) || !Enum.IsDefined(r.Comparison) || !Enum.IsDefined(r.Aggregation))
            return Bad("Unknown signal, severity, comparison or aggregation.");
        if (r.MinLogLevel is { } l && !Enum.IsDefined(l)) return Bad("Unknown log level.");
        if (!double.IsFinite(r.Threshold)) return Bad("Threshold must be a finite number.");

        switch (r.Signal)
        {
            case AlertSignal.SecurityEvents when !Enum.TryParse<SecuritySeverity>(r.MetricName, out var s) || !Enum.IsDefined(s) || s == SecuritySeverity.Info:
                return Bad("Choose the minimum severity: Low, Medium, High or Critical.");
            case AlertSignal.Metric when string.IsNullOrWhiteSpace(r.MetricName):
                return Bad("A metric name is required for metric alerts.");
            case AlertSignal.TraceLatency when r.Aggregation is not (MetricAggregation.Avg or MetricAggregation.Max):
                return Bad("Latency alerts support Avg or Max only.");
            case AlertSignal.HostMetric when r.MetricName is null || !Infra.InfraRules.HostMetricNames.Contains(r.MetricName.Trim()):
                return Bad($"Choose a host metric: {string.Join(", ", Infra.InfraRules.HostMetricNames)}.");
            case AlertSignal.HostMetric when r.Aggregation is not (MetricAggregation.Avg or MetricAggregation.Max):
                return Bad("Host metric alerts support Avg or Max only.");
        }

        if (r.Comparison == AlertComparison.AboveBaseline)
        {
            var countable = r.Signal is AlertSignal.LogCount or AlertSignal.TraceErrors;
            var averaged = r.Signal is AlertSignal.Metric or AlertSignal.HostMetric or AlertSignal.TraceLatency && r.Aggregation == MetricAggregation.Avg;
            if (!countable && !averaged) return Bad("'Above usual' works with log count, trace errors, and averages of metrics, host metrics or latency.");
        }

        if (r.ApplicationId is { } appId && !await db.Applications.AnyAsync(a => a.Id == appId && a.OrganizationId == orgId && !a.IsArchived, ct))
            return Bad("Application not found.");
        var channelIds = r.ChannelIds.Concat(r.EscalationChannelIds).Distinct().ToList();
        if (channelIds.Count > 0 && await db.NotificationChannels.CountAsync(c => c.OrganizationId == orgId && channelIds.Contains(c.Id), ct) != channelIds.Count)
            return Bad("One or more notification channels were not found.");
        return null;
    }

    private static void Apply(AlertRule rule, AlertRuleRequest r)
    {
        rule.Name = r.Name.Trim();
        rule.ApplicationId = r.Signal is AlertSignal.MonitorsDown or AlertSignal.CertificateExpiry ? null : r.ApplicationId;
        rule.RepeatSuppressMinutes = r.RepeatSuppressMinutes;
        rule.EscalateAfterMinutes = r.EscalateAfterMinutes;
        rule.EscalationChannelIds = r.EscalationChannelIds.Distinct().ToList();
        rule.Signal = r.Signal;
        rule.Severity = r.Severity;
        // Only the parameters that belong to the signal are kept, so a rule never carries stale unrelated settings.
        rule.MetricName = r.Signal is AlertSignal.Metric or AlertSignal.HostMetric or AlertSignal.SecurityEvents ? r.MetricName!.Trim() : null;
        rule.Aggregation = r.Signal is AlertSignal.Metric or AlertSignal.TraceLatency or AlertSignal.HostMetric ? r.Aggregation : MetricAggregation.Avg;
        rule.MinLogLevel = r.Signal == AlertSignal.LogCount ? r.MinLogLevel : null;
        rule.SearchText = r.Signal == AlertSignal.LogCount && !string.IsNullOrWhiteSpace(r.SearchText) ? r.SearchText.Trim() : null;
        rule.Comparison = r.Comparison;
        rule.Threshold = r.Threshold;
        rule.WindowMinutes = r.WindowMinutes;
        rule.Enabled = r.Enabled;
        rule.ChannelIds = r.ChannelIds.Distinct().ToList();
    }

    private static AlertRuleDto ToDto(AlertRule r) => new(
        r.Id, r.ApplicationId, r.Name, r.Signal, r.Severity, r.MetricName, r.Aggregation, r.MinLogLevel, r.SearchText, r.Comparison,
        r.Threshold, r.WindowMinutes, r.Enabled, r.ChannelIds, r.State, r.StateSince is { } s ? DateTime.SpecifyKind(s, DateTimeKind.Utc) : null,
        r.LastEvaluatedAt is { } e ? DateTime.SpecifyKind(e, DateTimeKind.Utc) : null, r.LastValue, r.LastError, r.CreatedAt,
        r.RepeatSuppressMinutes, r.EscalateAfterMinutes, r.EscalationChannelIds);
}
