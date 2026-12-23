using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using dSecure.API.Accounts;
using dSecure.API.Security;
using dSecure.API.SecurityMonitoring;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

public sealed record SecurityEventDto(
    long Id, Guid? ApplicationId, SecurityCategory Category, SecuritySeverity Severity, SecurityEventStatus Status, string Title,
    string? Evidence, string? SourceIp, string? Resource, string? TraceId, int Count, DateTime FirstSeen, DateTime LastSeen);
public sealed record CategoryCount(SecurityCategory Category, int Events);
public sealed record SeverityCount(SecuritySeverity Severity, int Events);
public sealed record SourceCount(string SourceIp, long Hits);
public sealed record SecurityOverview(int Open, IReadOnlyList<SeverityCount> Severities, IReadOnlyList<CategoryCount> Categories, IReadOnlyList<SourceCount> TopSources);
public sealed record IndicatorDto(long Id, IndicatorType Type, string Value, string? Note, DateTime CreatedAt);
public sealed record FeedSummary(string Name, int Entries, DateTime UpdatedAt);
public sealed record IndicatorList(IReadOnlyList<IndicatorDto> Own, IReadOnlyList<FeedSummary> Feeds);
public sealed record AddIndicatorRequest(IndicatorType Type, string Value, string? Note);
public sealed record SetSecurityStatusRequest(SecurityEventStatus Status);

[ApiController]
[Route("api/security")]
[Authorize]
public sealed class SecurityController(AppDbContext db, IAuditLog audit, IMemoryCache cache) : ControllerBase
{
    private const int MaxIndicatorsPerOrg = 1000;

    /// <summary>Open events of severity Low and above seen in the last <paramref name="hours"/>.</summary>
    [HttpGet("overview")]
    public async Task<SecurityOverview> Overview([FromQuery] Guid? applicationId, [FromQuery] int hours = 24, CancellationToken ct = default)
    {
        var q = Scoped(applicationId, hours).Where(e => e.Status == SecurityEventStatus.Open && e.Severity != SecuritySeverity.Info);
        var severities = await q.GroupBy(e => e.Severity).Select(g => new SeverityCount(g.Key, g.Count())).ToListAsync(ct);
        var categories = await q.GroupBy(e => e.Category).Select(g => new CategoryCount(g.Key, g.Count())).ToListAsync(ct);
        var sources = await q.Where(e => e.SourceIp != null).GroupBy(e => e.SourceIp!)
            .Select(g => new { Ip = g.Key, Hits = g.Sum(x => (long)x.Count) }).OrderByDescending(x => x.Hits).Take(5).ToListAsync(ct);
        return new SecurityOverview(severities.Sum(s => s.Events), severities,
            categories.OrderByDescending(c => c.Events).ToList(), sources.Select(s => new SourceCount(s.Ip, s.Hits)).ToList());
    }

    /// <summary>The timeline, newest first. Info events (single attempts below a threshold) are left out unless asked for.</summary>
    [HttpGet("events")]
    public async Task<PagedResult<SecurityEventDto>> Events(
        [FromQuery] Guid? applicationId, [FromQuery] SecurityCategory? category, [FromQuery] SecuritySeverity? severity,
        [FromQuery] SecurityEventStatus? status, [FromQuery] string? ip, [FromQuery] bool includeInfo = false,
        [FromQuery] int hours = 24, [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        page = Math.Clamp(page, 1, 10_000);
        pageSize = Math.Clamp(pageSize, 1, 200);
        var q = Scoped(applicationId, hours);
        if (category is not null) q = q.Where(e => e.Category == category);
        if (severity is not null) q = q.Where(e => e.Severity == severity);
        else if (!includeInfo) q = q.Where(e => e.Severity != SecuritySeverity.Info);
        if (status is not null) q = q.Where(e => e.Status == status);
        if (!string.IsNullOrWhiteSpace(ip)) q = q.Where(e => e.SourceIp == ip.Trim());
        var total = await q.LongCountAsync(ct);
        var rows = await q.OrderByDescending(e => e.LastSeen).ThenByDescending(e => e.Id).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PagedResult<SecurityEventDto>(rows.Select(ToDto).ToList(), page, pageSize, total);
    }

    [HttpPost("events/{id:long}/status")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<SecurityEventDto>> SetStatus(long id, SetSecurityStatusRequest req, CancellationToken ct)
    {
        if (!Enum.IsDefined(req.Status)) return Bad("Unknown status.");
        var orgId = User.OrgId();
        var e = await db.SecurityEvents.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == orgId, ct);
        if (e is null) return NotFound();
        if (e.Status != req.Status)
        {
            e.Status = req.Status;
            audit.Record(orgId, AuditActions.SecurityEventStatusChanged, "securityevent", id.ToString(), $"{req.Status}: {e.Title}");
            await db.SaveChangesAsync(ct);
        }
        return ToDto(e);
    }

    [HttpGet("indicators")]
    public async Task<IndicatorList> Indicators(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var own = await db.ThreatIndicators.AsNoTracking().Where(i => i.OrganizationId == orgId).OrderByDescending(i => i.CreatedAt).ToListAsync(ct);
        var feeds = await db.ThreatIndicators.AsNoTracking().Where(i => i.OrganizationId == null)
            .GroupBy(i => i.Source).Select(g => new { g.Key, Count = g.Count(), At = g.Max(x => x.CreatedAt) }).ToListAsync(ct);
        return new IndicatorList(own.Select(ToDto).ToList(), feeds.Select(f => new FeedSummary(f.Key, f.Count, Utc(f.At))).ToList());
    }

    [HttpPost("indicators")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<IndicatorDto>> AddIndicator(AddIndicatorRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var value = req.Value?.Trim() ?? "";
        if (!Enum.IsDefined(req.Type)) return Bad("Unknown indicator type.");
        if (value.Length is 0 or > 200) return Bad("Enter a value of up to 200 characters.");
        if (req.Type == IndicatorType.Ip && !ThreatFeeds.TryParseNetwork(value, out _)) return Bad("Enter an IP address or a CIDR block no wider than /8.");
        if (req.Note is { Length: > 300 }) return Bad("The note can be up to 300 characters.");
        if (await db.ThreatIndicators.CountAsync(i => i.OrganizationId == orgId, ct) >= MaxIndicatorsPerOrg)
            return Conflict(new ProblemDetails { Status = 409, Title = $"At most {MaxIndicatorsPerOrg} indicators per organization." });
        if (await db.ThreatIndicators.AnyAsync(i => i.OrganizationId == orgId && i.Type == req.Type && i.Value == value, ct))
            return Conflict(new ProblemDetails { Status = 409, Title = "That value is already listed." });

        var indicator = new ThreatIndicator { OrganizationId = orgId, Type = req.Type, Value = value, Note = req.Note?.Trim(), Source = "Your block list" };
        db.ThreatIndicators.Add(indicator);
        audit.Record(orgId, AuditActions.ThreatIndicatorAdded, "indicator", null, $"{req.Type}: {value}");
        await db.SaveChangesAsync(ct);
        cache.Remove(SecurityDetector.CacheKey(orgId));
        return ToDto(indicator);
    }

    [HttpDelete("indicators/{id:long}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> RemoveIndicator(long id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var i = await db.ThreatIndicators.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == orgId, ct);
        if (i is null) return NotFound();
        db.ThreatIndicators.Remove(i);
        audit.Record(orgId, AuditActions.ThreatIndicatorRemoved, "indicator", id.ToString(), $"{i.Type}: {i.Value}");
        await db.SaveChangesAsync(ct);
        cache.Remove(SecurityDetector.CacheKey(orgId));
        return NoContent();
    }

    private IQueryable<SecurityEvent> Scoped(Guid? applicationId, int hours)
    {
        var orgId = User.OrgId();
        var from = DateTime.UtcNow.AddHours(-Math.Clamp(hours, 1, 24 * 90));
        var q = db.SecurityEvents.AsNoTracking().Where(e => e.OrganizationId == orgId && e.LastSeen >= from);
        return applicationId is null ? q : q.Where(e => e.ApplicationId == applicationId);
    }

    private ActionResult Bad(string message) => BadRequest(new ProblemDetails { Status = 400, Title = message });
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static IndicatorDto ToDto(ThreatIndicator i) => new(i.Id, i.Type, i.Value, i.Note, Utc(i.CreatedAt));
    private static SecurityEventDto ToDto(SecurityEvent e) => new(e.Id, e.ApplicationId, e.Category, e.Severity, e.Status, e.Title, e.Evidence,
        e.SourceIp, e.Resource, e.TraceId, e.Count, Utc(e.FirstSeen), Utc(e.LastSeen));
}
