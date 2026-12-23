using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using dSecure.API.Accounts;
using dSecure.API.Alerting;
using dSecure.API.Monitoring;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

public sealed record MonitorRequest(
    [Required, MaxLength(120)] string Name, MonitorType Type, [Required, MaxLength(500)] string Target,
    [Range(60, 3600)] int IntervalSeconds, [Range(100, 599)] int? ExpectedStatus, [MaxLength(200)] string? Keyword,
    [Range(1, 10)] int FailureThreshold, bool Enabled);

public sealed record MonitorDto(
    Guid Id, string Name, MonitorType Type, string Target, int IntervalSeconds, int? ExpectedStatus, string? Keyword, int FailureThreshold, bool Enabled,
    MonitorStatus Status, DateTime? StatusSince, DateTime? LastCheckedAt, double? LastLatencyMs, string? LastError,
    DateTime? CertExpiresAt, string? CertIssuer, string? DnsAnswer, DateTime? DnsChangedAt, double? Uptime24h, double? AvgLatency24h);

public sealed record MonitorPoint(DateTime Time, bool Up, double? LatencyMs, string? Error);

[ApiController]
[Route("api/monitors")]
[Authorize]
public sealed class MonitorsController(AppDbContext db, MonitorRunner runner, IAuditLog audit, IOptions<MonitoringOptions> options) : ControllerBase
{
    private const int MaxMonitorsPerOrg = 20;

    [HttpGet]
    public async Task<List<MonitorDto>> List(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var monitors = await db.Monitors.AsNoTracking().Where(m => m.OrganizationId == orgId).OrderBy(m => m.Name).ToListAsync(ct);
        var from = DateTime.UtcNow.AddDays(-1);
        var stats = await db.MonitorResults.Where(r => r.OrganizationId == orgId && r.Timestamp >= from).GroupBy(r => r.MonitorId)
            .Select(g => new { g.Key, Total = g.Count(), Up = g.Count(x => x.Up), Latency = g.Average(x => x.LatencyMs) })
            .ToDictionaryAsync(x => x.Key, ct);
        return monitors.Select(m => stats.TryGetValue(m.Id, out var s) ? ToDto(m, 100.0 * s.Up / s.Total, s.Latency) : ToDto(m, null, null)).ToList();
    }

    /// <summary>Check history, oldest first (at most the newest 1000 in the window).</summary>
    [HttpGet("{id:guid}/results")]
    public async Task<ActionResult<List<MonitorPoint>>> Results(Guid id, [FromQuery] int hours = 24, CancellationToken ct = default)
    {
        var orgId = User.OrgId();
        if (!await db.Monitors.AnyAsync(m => m.Id == id && m.OrganizationId == orgId, ct)) return NotFound();
        var from = DateTime.UtcNow.AddHours(-Math.Clamp(hours, 1, 24 * 30));
        var rows = await db.MonitorResults.AsNoTracking().Where(r => r.MonitorId == id && r.OrganizationId == orgId && r.Timestamp >= from)
            .OrderByDescending(r => r.Timestamp).Take(1000).ToListAsync(ct);
        return rows.AsEnumerable().Reverse().Select(r => new MonitorPoint(Utc(r.Timestamp), r.Up, r.LatencyMs, r.Error)).ToList();
    }

    [HttpPost]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<MonitorDto>> Create(MonitorRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        if (Invalid(req) is { } error) return Bad(error);
        if (await db.Monitors.CountAsync(m => m.OrganizationId == orgId, ct) >= MaxMonitorsPerOrg)
            return Conflict(new ProblemDetails { Status = 409, Title = $"At most {MaxMonitorsPerOrg} monitors per organization." });
        var m = new UptimeMonitor { OrganizationId = orgId };
        Apply(m, req);
        db.Monitors.Add(m);
        audit.Record(orgId, AuditActions.MonitorCreated, "monitor", m.Id.ToString(), $"{m.Name} ({m.Type})");
        await db.SaveChangesAsync(ct);
        return ToDto(m, null, null);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<MonitorDto>> Update(Guid id, MonitorRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var m = await db.Monitors.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == orgId, ct);
        if (m is null) return NotFound();
        if (Invalid(req) is { } error) return Bad(error);
        if (m.Type != req.Type || m.Target != req.Target.Trim())
        {
            // A new target starts from nothing: the old state says nothing about it.
            m.Status = MonitorStatus.Pending;
            m.ConsecutiveFailures = 0;
            m.CertExpiresAt = null; m.CertIssuer = null; m.DnsAnswer = null; m.DnsChangedAt = null;
        }
        Apply(m, req);
        audit.Record(orgId, AuditActions.MonitorUpdated, "monitor", id.ToString(), m.Name);
        await db.SaveChangesAsync(ct);
        return ToDto(m, null, null);
    }

    /// <summary>Checks now, at most once every 10 seconds per monitor.</summary>
    [HttpPost("{id:guid}/check")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<MonitorDto>> CheckNow(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var m = await db.Monitors.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == orgId, ct);
        if (m is null) return NotFound();
        if (m.LastCheckedAt is null || DateTime.UtcNow - m.LastCheckedAt > TimeSpan.FromSeconds(10)) await runner.CheckAsync([m], ct);
        return ToDto(m, null, null);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var m = await db.Monitors.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == orgId, ct);
        if (m is null) return NotFound();
        await db.VulnerabilityFindings.Where(f => f.OrganizationId == orgId && f.SourceId == id).ExecuteDeleteAsync(ct);
        db.Monitors.Remove(m);
        audit.Record(orgId, AuditActions.MonitorDeleted, "monitor", id.ToString(), m.Name);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private string? Invalid(MonitorRequest r)
    {
        if (!Enum.IsDefined(r.Type)) return "Unknown monitor type.";
        var target = r.Target.Trim();
        var allowPrivate = options.Value.AllowPrivateTargets;
        switch (r.Type)
        {
            case MonitorType.Http:
                return OutboundPolicy.ValidateUrl(target, allowPrivate, out _);
            case MonitorType.Tcp:
                if (!MonitorChecker.TryParseHostPort(target, out var host, out _)) return "Enter the target as host:port.";
                return Private(host, allowPrivate);
            default:
                return Uri.CheckHostName(target) == UriHostNameType.Unknown ? "Enter a host name or IP address." : Private(target, allowPrivate);
        }
    }

    /// <summary>A friendly early refusal; the check itself is what enforces it (names can resolve to anything later).</summary>
    private static string? Private(string host, bool allowPrivate) =>
        !allowPrivate && (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || System.Net.IPAddress.TryParse(host, out var ip) && !OutboundPolicy.IsPublicAddress(ip))
            ? "Private and loopback addresses cannot be monitored." : null;

    private static void Apply(UptimeMonitor m, MonitorRequest r)
    {
        m.Name = r.Name.Trim();
        m.Type = r.Type;
        m.Target = r.Target.Trim();
        m.IntervalSeconds = r.IntervalSeconds;
        m.ExpectedStatus = r.Type == MonitorType.Http ? r.ExpectedStatus : null;
        m.Keyword = r.Type == MonitorType.Http && !string.IsNullOrWhiteSpace(r.Keyword) ? r.Keyword.Trim() : null;
        m.FailureThreshold = r.FailureThreshold;
        m.Enabled = r.Enabled;
        m.NextCheckAt = DateTime.UtcNow;
    }

    private ActionResult Bad(string message) => BadRequest(new ProblemDetails { Status = 400, Title = message });
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? d) => d is { } v ? Utc(v) : null;
    private static MonitorDto ToDto(UptimeMonitor m, double? uptime, double? latency) => new(
        m.Id, m.Name, m.Type, m.Target, m.IntervalSeconds, m.ExpectedStatus, m.Keyword, m.FailureThreshold, m.Enabled, m.Status, Utc(m.StatusSince),
        Utc(m.LastCheckedAt), m.LastLatencyMs, m.LastError, Utc(m.CertExpiresAt), m.CertIssuer, m.DnsAnswer, Utc(m.DnsChangedAt), uptime, latency);
}
