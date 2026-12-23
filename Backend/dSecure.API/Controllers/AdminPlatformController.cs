using System.Diagnostics;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using dSecure.API.Admin;
using dSecure.API.Contracts;
using dSecure.API.Email;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

/// <summary>Super admin: platform-wide analytics, usage, health, maintenance, announcements and the admin audit log.</summary>
[ApiController]
[Route("api/admin")]
[Authorize(Policy = Policies.SuperAdmin)]
public sealed class AdminPlatformController(
    AppDbContext db, IPlatformAudit audit, PlatformSettingsCache settings, WorkerStatusRegistry workers, IEmailTransport email,
    IHostEnvironment env) : ControllerBase
{
    private static readonly DateTime ProcessStart = DateTime.UtcNow;

    private sealed class SizeRow { public string Name { get; set; } = ""; public long Bytes { get; set; } }

    // ------------------------------------------------------------------ analytics
    [HttpGet("overview")]
    public async Task<AdminOverviewDto> Overview(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var d7 = now.AddDays(-7);
        var d30 = now.AddDays(-30);
        var day30 = now.Date.AddDays(-29);
        var hours24 = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc).AddHours(-23);

        var customers = db.Users.AsNoTracking().Where(u => !u.IsSuperAdmin);
        var orgs = db.Organizations.AsNoTracking().Where(o => !o.IsPlatform);

        async Task<List<DailyCountDto>> Daily(IQueryable<DateTime> created)
        {
            var rows = await created.Where(c => c >= day30).GroupBy(c => c.Date).Select(g => new { Day = g.Key, N = g.LongCount() }).ToListAsync(ct);
            var byDay = rows.ToDictionary(r => DateTime.SpecifyKind(r.Day, DateTimeKind.Utc), r => r.N);
            return Enumerable.Range(0, 30).Select(i => day30.AddDays(i)).Select(d => new DailyCountDto(d, byDay.GetValueOrDefault(d))).ToList();
        }

        async Task<Dictionary<long, long>> Hourly(IQueryable<DateTime> times)
        {
            var rows = await times.Where(t => t >= hours24)
                .GroupBy(t => (long)Math.Floor((t - hours24).TotalSeconds / 3600)).Select(g => new { Slot = g.Key, N = g.LongCount() }).ToListAsync(ct);
            return rows.ToDictionary(r => r.Slot, r => r.N);
        }

        var logsByHour = await Hourly(db.Logs.AsNoTracking().Select(l => l.Timestamp));
        var spansByHour = await Hourly(db.Spans.AsNoTracking().Select(s => s.StartTime));
        var metricsByHour = await Hourly(db.MetricPoints.AsNoTracking().Select(p => p.Timestamp));
        var hourly = Enumerable.Range(0, 24).Select(i => new HourlyIngestDto(hours24.AddHours(i),
            logsByHour.GetValueOrDefault(i), spansByHour.GetValueOrDefault(i), metricsByHour.GetValueOrDefault(i))).ToList();

        return new AdminOverviewDto(
            Customers: await customers.LongCountAsync(ct),
            VerifiedCustomers: await customers.LongCountAsync(u => u.EmailVerifiedAt != null, ct),
            DisabledCustomers: await customers.LongCountAsync(u => u.DisabledAt != null, ct),
            NewCustomers7d: await customers.LongCountAsync(u => u.CreatedAt >= d7, ct),
            NewCustomers30d: await customers.LongCountAsync(u => u.CreatedAt >= d30, ct),
            Organizations: await orgs.LongCountAsync(ct),
            ActiveOrganizations7d: await orgs.LongCountAsync(o => db.ApiKeys.Any(k => k.OrganizationId == o.Id && k.LastUsedAt >= d7), ct),
            SuspendedOrganizations: await orgs.LongCountAsync(o => o.SuspendedAt != null, ct),
            NewOrganizations30d: await orgs.LongCountAsync(o => o.CreatedAt >= d30, ct),
            OpenIncidents: await db.Incidents.LongCountAsync(i => i.Status != IncidentStatus.Resolved && i.Status != IncidentStatus.Closed, ct),
            FiringRules: await db.AlertRules.LongCountAsync(r => r.State == AlertState.Firing, ct),
            Ingestion24h: new AdminUsageDto(hourly.Sum(h => h.Logs), hourly.Sum(h => h.Spans), hourly.Sum(h => h.MetricPoints)),
            CustomerGrowth: await Daily(customers.Select(u => u.CreatedAt)),
            OrganizationGrowth: await Daily(orgs.Select(o => o.CreatedAt)),
            IngestionByHour: hourly);
    }

    /// <summary>Who uses the most: telemetry rows per organization in the last <paramref name="hours"/>, plus table and database sizes.</summary>
    [HttpGet("usage")]
    public async Task<AdminUsageReportDto> Usage([FromQuery] int hours = 24, CancellationToken ct = default)
    {
        hours = Math.Clamp(hours, 1, 24 * 31);
        var since = DateTime.UtcNow.AddHours(-hours);

        var logs = await db.Logs.AsNoTracking().Where(l => l.Timestamp >= since).GroupBy(l => l.OrganizationId).Select(g => new { Org = g.Key, N = g.LongCount() }).ToListAsync(ct);
        var spans = await db.Spans.AsNoTracking().Where(s => s.StartTime >= since).GroupBy(s => s.OrganizationId).Select(g => new { Org = g.Key, N = g.LongCount() }).ToListAsync(ct);
        var metrics = await db.MetricPoints.AsNoTracking().Where(p => p.Timestamp >= since).GroupBy(p => p.OrganizationId).Select(g => new { Org = g.Key, N = g.LongCount() }).ToListAsync(ct);

        var ids = logs.Select(x => x.Org).Concat(spans.Select(x => x.Org)).Concat(metrics.Select(x => x.Org)).Distinct().ToList();
        var names = await db.Organizations.AsNoTracking().Where(o => ids.Contains(o.Id)).Select(o => new { o.Id, o.Name, Suspended = o.SuspendedAt != null }).ToDictionaryAsync(o => o.Id, ct);
        var rows = ids.Select(id =>
        {
            long L = logs.FirstOrDefault(x => x.Org == id)?.N ?? 0, S = spans.FirstOrDefault(x => x.Org == id)?.N ?? 0, M = metrics.FirstOrDefault(x => x.Org == id)?.N ?? 0;
            return new AdminUsageRowDto(id, names.TryGetValue(id, out var o) ? o.Name : "(deleted)", o?.Suspended ?? false, L, S, M, L + S + M);
        }).OrderByDescending(r => r.Total).Take(50).ToList();

        var storage = await db.Database.SqlQueryRaw<SizeRow>(
            """
            SELECT c.relname AS "Name", pg_total_relation_size(c.oid) AS "Bytes"
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind = 'r'
            ORDER BY 2 DESC LIMIT 15
            """).ToListAsync(ct);
        var dbBytes = (await db.Database.SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"").ToListAsync(ct)).Single();

        return new AdminUsageReportDto(hours, new AdminUsageDto(logs.Sum(x => x.N), spans.Sum(x => x.N), metrics.Sum(x => x.N)), rows,
            storage.Select(s => new StorageRowDto(s.Name, s.Bytes)).ToList(), dbBytes);
    }

    // ------------------------------------------------------------------ system
    [HttpGet("system")]
    public async Task<AdminSystemDto> SystemStatus(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var components = new List<ComponentHealthDto>();

        var sw = Stopwatch.StartNew();
        try
        {
            await db.Database.ExecuteSqlRawAsync("SELECT 1", ct);
            sw.Stop();
            components.Add(new ComponentHealthDto("Database", sw.ElapsedMilliseconds > 500 ? "degraded" : "ok", $"{sw.ElapsedMilliseconds} ms round trip"));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            components.Add(new ComponentHealthDto("Database", "down", ex.GetType().Name));
        }

        components.Add(email.IsConfigured
            ? new ComponentHealthDto("Email (SMTP)", "ok", "SMTP is configured")
            : new ComponentHealthDto("Email (SMTP)", "degraded", "SMTP is not configured: emails are queued and not sent"));

        var snapshot = workers.Snapshot();
        foreach (var w in snapshot)
        {
            if (!w.Enabled) { components.Add(new ComponentHealthDto($"Job: {w.Name}", "degraded", "disabled by configuration")); continue; }
            var overdue = w.LastRunAt is null
                ? (now - ProcessStart).TotalSeconds > w.IntervalSeconds * 3 + 60
                : (now - w.LastRunAt.Value).TotalSeconds > w.IntervalSeconds * 3 + 60;
            var status = w.LastError is not null || overdue ? "degraded" : "ok";
            components.Add(new ComponentHealthDto($"Job: {w.Name}", status, w.LastError ?? (overdue ? "has not run recently" : null)));
        }

        var emailPending = db.EmailMessages.AsNoTracking().Where(m => m.Status == EmailStatus.Pending);
        var oldestEmail = await emailPending.MinAsync(m => (DateTime?)m.CreatedAt, ct);
        var alertPending = db.AlertEvents.AsNoTracking().Where(e => e.DeliveryStatus == DeliveryStatus.Pending);
        var oldestAlert = await alertPending.MinAsync(e => (DateTime?)e.Timestamp, ct);
        var queues = new List<QueueDto>
        {
            new("Email outbox", await emailPending.LongCountAsync(ct), await db.EmailMessages.LongCountAsync(m => m.Status == EmailStatus.Failed, ct), oldestEmail is null ? null : (now - oldestEmail.Value).TotalSeconds),
            new("Alert notifications", await alertPending.LongCountAsync(ct), await db.AlertEvents.LongCountAsync(e => e.DeliveryStatus == DeliveryStatus.Failed, ct), oldestAlert is null ? null : (now - oldestAlert.Value).TotalSeconds),
        };
        foreach (var q in queues.Where(q => q.OldestPendingSeconds > 900))
            components.Add(new ComponentHealthDto($"Queue: {q.Name}", "degraded", $"oldest item has waited {q.OldestPendingSeconds / 60:0} min"));

        var maintenance = await db.PlatformSettings.AsNoTracking().FirstAsync(ct);
        return new AdminSystemDto(components, snapshot, queues, maintenance.MaintenanceMode, maintenance.MaintenanceMessage, now,
            (now - ProcessStart).TotalSeconds, env.EnvironmentName, System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription);
    }

    /// <summary>
    /// Maintenance mode: customers get 503 on every API call (including ingestion, which exporters retry) except sign-in,
    /// announcements and the admin portal. Super admins keep full access. Takes effect within a few seconds on every instance.
    /// </summary>
    [HttpPut("maintenance")]
    public async Task<IActionResult> SetMaintenance(MaintenanceRequest req, CancellationToken ct)
    {
        var s = await db.PlatformSettings.FirstAsync(ct);
        s.MaintenanceMode = req.Enabled;
        s.MaintenanceMessage = string.IsNullOrWhiteSpace(req.Message) ? null : req.Message.Trim();
        s.UpdatedAt = DateTime.UtcNow;
        s.UpdatedBy = User.FindFirst("email")?.Value;
        audit.Record(PlatformActions.MaintenanceChanged, "platform", null, null, req.Enabled ? $"enabled: {s.MaintenanceMessage ?? "(default message)"}" : "disabled");
        await db.SaveChangesAsync(ct);
        settings.Invalidate();
        return NoContent();
    }

    // ------------------------------------------------------------------ audit
    [HttpGet("audit")]
    public async Task<PlatformAuditPageDto> Audit([FromQuery] string? action, [FromQuery] Guid? organizationId, [FromQuery] long? before, [FromQuery] int limit = 50, CancellationToken ct = default)
    {
        limit = Math.Clamp(limit, 1, 100);
        var q = db.PlatformAudit.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(action))
        {
            var a = action.Trim();
            q = a.EndsWith('.') ? q.Where(e => e.Action.StartsWith(a)) : q.Where(e => e.Action == a);
        }
        if (organizationId is { } org) q = q.Where(e => e.TargetOrganizationId == org);
        if (before is { } b) q = q.Where(e => e.Id < b);

        var rows = await q.OrderByDescending(e => e.Id).Take(limit + 1).ToListAsync(ct);
        var more = rows.Count > limit;
        var page = rows.Take(limit).Select(e => new PlatformAuditEntryDto(e.Id, DateTime.SpecifyKind(e.Timestamp, DateTimeKind.Utc), e.ActorEmail,
            e.Action, e.TargetType, e.TargetId, e.TargetOrganizationId, e.Detail, e.Ip)).ToList();
        return new PlatformAuditPageDto(page, more ? page[^1].Id : null);
    }

    // ------------------------------------------------------------------ announcements
    [HttpGet("announcements")]
    public async Task<List<AnnouncementDto>> Announcements(CancellationToken ct) =>
        await db.Announcements.AsNoTracking().OrderByDescending(a => a.CreatedAt).Take(100)
            .Select(a => new AnnouncementDto(a.Id, a.Title, a.Body, a.Severity, a.StartsAt, a.EndsAt, a.CreatedAt, a.CreatedBy, a.ArchivedAt != null)).ToListAsync(ct);

    [HttpPost("announcements")]
    public async Task<ActionResult<AnnouncementDto>> CreateAnnouncement(CreateAnnouncementRequest req, CancellationToken ct)
    {
        if (!Enum.IsDefined(req.Severity)) return BadRequest(new ProblemDetails { Status = 400, Title = "Unknown severity." });
        var starts = req.StartsAt?.ToUtc() ?? DateTime.UtcNow;
        var ends = req.EndsAt?.ToUtc();
        if (ends is not null && ends <= starts) return BadRequest(new ProblemDetails { Status = 400, Title = "The end must be after the start." });

        var a = new Announcement
        {
            Title = req.Title.Trim(), Body = req.Body.Trim(), Severity = req.Severity, StartsAt = starts, EndsAt = ends,
            CreatedBy = User.FindFirst("email")?.Value,
        };
        db.Announcements.Add(a);
        audit.Record(PlatformActions.AnnouncementCreated, "announcement", a.Id.ToString(), null, $"{a.Severity}: {a.Title}");
        await db.SaveChangesAsync(ct);
        return new AnnouncementDto(a.Id, a.Title, a.Body, a.Severity, a.StartsAt, a.EndsAt, a.CreatedAt, a.CreatedBy, false);
    }

    [HttpDelete("announcements/{id:guid}")]
    public async Task<IActionResult> ArchiveAnnouncement(Guid id, CancellationToken ct)
    {
        var a = await db.Announcements.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (a is null) return NotFound();
        a.ArchivedAt ??= DateTime.UtcNow;
        audit.Record(PlatformActions.AnnouncementArchived, "announcement", id.ToString(), null, a.Title);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }
}

/// <summary>Customer-facing: the announcements currently in effect, for the banner at the top of the app.</summary>
[ApiController]
[Route("api/announcements")]
[Authorize]
public sealed class AnnouncementsController(AppDbContext db) : ControllerBase
{
    [HttpGet]
    public async Task<List<AnnouncementDto>> Active(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        return await db.Announcements.AsNoTracking()
            .Where(a => a.ArchivedAt == null && a.StartsAt <= now && (a.EndsAt == null || a.EndsAt > now))
            .OrderByDescending(a => a.Severity).ThenByDescending(a => a.StartsAt).Take(5)
            .Select(a => new AnnouncementDto(a.Id, a.Title, a.Body, a.Severity, a.StartsAt, a.EndsAt, a.CreatedAt, null, false)).ToListAsync(ct);
    }
}

/// <summary>Lets any signed-in user ask whether they are a super admin and whether the portal is usable for them (MFA).</summary>
[ApiController]
[Route("api/admin/me")]
[Authorize]
public sealed class AdminMeController(IOptionsSnapshot<SuperAdminOptions> options) : ControllerBase
{
    [HttpGet]
    public AdminMeDto Me()
    {
        var sa = User.HasClaim(Claims.SuperAdmin, "1");
        var mfa = User.HasClaim(Claims.Mfa, "1");
        var required = options.Value.RequireMfa;
        return new AdminMeDto(sa, mfa, required, sa && (!required || mfa));
    }
}
