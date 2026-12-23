using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Admin;
using dSecure.API.Alerting;
using dSecure.API.Email;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Reports;

/// <summary>Emails the schedules that are due. Recipients are re-checked at send time, so former members get nothing.</summary>
public sealed class ReportProcessor(AppDbContext db, ReportBuilder reports, IEmailService email)
{
    private const long LockKey = 0x64536563_52707473; // one instance at a time

    public async Task<int> RunDueAsync(DateTime nowUtc, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock({LockKey}) AS \"Value\"").SingleAsync(ct)) return 0;

        var due = await db.ReportSchedules.Where(s => s.NextRunAt <= nowUtc
                && db.Organizations.Any(o => o.Id == s.OrganizationId && o.SuspendedAt == null && (o.PlanEndsAt == null || o.PlanEndsAt > nowUtc)))
            .OrderBy(s => s.NextRunAt).Take(50).ToListAsync(ct);
        foreach (var s in due)
        {
            var from = s.Frequency switch { ReportFrequency.Daily => nowUtc.AddDays(-1), ReportFrequency.Weekly => nowUtc.AddDays(-7), _ => nowUtc.AddMonths(-1) };
            var report = await reports.BuildAsync(s.OrganizationId, s.Type, from, nowUtc, ct);
            foreach (var to in await EmailChannel.MembersAmongAsync(db, s.OrganizationId, EmailChannel.Parse(s.Recipients), ct))
                email.Enqueue(new EmailRequest(to, null, $"{s.Frequency} {report.Title}", Html(report), Text(report), nowUtc.AddDays(2)));
            s.LastRunAt = nowUtc;
            s.NextRunAt = Next(s.Frequency, nowUtc);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return due.Count;
    }

    /// <summary>The next 06:00 UTC that starts a new day, week (Monday) or month.</summary>
    public static DateTime Next(ReportFrequency frequency, DateTime now)
    {
        var day = DateTime.SpecifyKind(now.Date.AddDays(1), DateTimeKind.Utc);
        while (frequency == ReportFrequency.Weekly && day.DayOfWeek != DayOfWeek.Monday) day = day.AddDays(1);
        while (frequency == ReportFrequency.Monthly && day.Day != 1) day = day.AddDays(1);
        return day.AddHours(6);
    }

    private static string Html(Report r)
    {
        var sb = new StringBuilder($"<div style=\"font-family:system-ui,sans-serif;color:#111\"><h2>{WebUtility.HtmlEncode(r.Title)}</h2><p>{r.From:yyyy-MM-dd} to {r.To:yyyy-MM-dd} (UTC)</p>");
        foreach (var s in r.Sections)
        {
            sb.Append($"<h3>{WebUtility.HtmlEncode(s.Title)}</h3>");
            if (s.Rows.Count == 0) { sb.Append("<p>Nothing to report.</p>"); continue; }
            sb.Append("<table cellpadding=\"4\" border=\"1\" style=\"border-collapse:collapse\"><tr>");
            foreach (var c in s.Columns) sb.Append($"<th>{WebUtility.HtmlEncode(c)}</th>");
            sb.Append("</tr>");
            foreach (var row in s.Rows)
                sb.Append("<tr>").AppendJoin("", row.Select(c => $"<td>{WebUtility.HtmlEncode(c)}</td>")).Append("</tr>");
            sb.Append("</table>");
        }
        return sb.Append("</div>").ToString();
    }

    private static string Text(Report r) =>
        $"{r.Title}: {r.From:yyyy-MM-dd} to {r.To:yyyy-MM-dd} (UTC)\n\n" + string.Join("\n\n", r.Sections.Select(s =>
            s.Title + "\n" + (s.Rows.Count == 0 ? "Nothing to report." : string.Join("\n", s.Rows.Select(row => string.Join(" | ", row))))));
}

public sealed class ReportWorker(IServiceScopeFactory scopes, WorkerStatusRegistry status, IConfiguration config, ILogger<ReportWorker> log) : BackgroundService
{
    private const string Name = "scheduled-reports";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var enabled = config.GetValue("Reports:Enabled", true);
        status.Register(Name, enabled, 600);
        if (!enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        while (true)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ReportProcessor>().RunDueAsync(DateTime.UtcNow, stoppingToken);
                status.Success(Name);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Scheduled reports failed");
                status.Failure(Name, ex);
            }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) return; }
            catch (OperationCanceledException) { return; }
        }
    }
}
