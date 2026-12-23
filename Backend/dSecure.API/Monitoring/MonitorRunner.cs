using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using dSecure.API.Admin;
using dSecure.API.Vulnerabilities;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Monitoring;

public sealed class MonitoringOptions
{
    public const string Section = "Monitoring";
    public bool Enabled { get; set; } = true;
    /// <summary>Lets monitors reach private and loopback addresses. Only for a single-tenant, self-hosted install.</summary>
    public bool AllowPrivateTargets { get; set; }
    public int RetentionDays { get; set; } = 30;
}

/// <summary>Claims due monitors and checks them. Claiming uses SKIP LOCKED, so several API instances never check the same one twice.</summary>
public sealed class MonitorRunner(AppDbContext db, IOptionsMonitor<MonitoringOptions> options)
{
    private const int Batch = 50;
    private const int Parallelism = 10;

    public async Task<int> RunDueAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var ids = await db.Database.SqlQuery<Guid>($"""
            UPDATE monitors SET "NextCheckAt" = {now} + make_interval(secs => "IntervalSeconds")
            WHERE "Id" IN (
                SELECT m."Id" FROM monitors m JOIN organizations o ON o."Id" = m."OrganizationId"
                WHERE m."Enabled" AND m."NextCheckAt" <= {now} AND o."SuspendedAt" IS NULL AND (o."PlanEndsAt" IS NULL OR o."PlanEndsAt" > {now})
                ORDER BY m."NextCheckAt" LIMIT {Batch} FOR UPDATE OF m SKIP LOCKED)
            RETURNING "Id" AS "Value"
            """).ToListAsync(ct);
        if (ids.Count == 0) return 0;
        await CheckAsync(await db.Monitors.Where(m => ids.Contains(m.Id)).ToListAsync(ct), ct);
        return ids.Count;
    }

    public async Task CheckAsync(IReadOnlyList<UptimeMonitor> monitors, CancellationToken ct)
    {
        var allowPrivate = options.CurrentValue.AllowPrivateTargets;
        var outcomes = new System.Collections.Concurrent.ConcurrentDictionary<Guid, CheckOutcome>();
        await Parallel.ForEachAsync(monitors, new ParallelOptions { MaxDegreeOfParallelism = Parallelism, CancellationToken = ct },
            async (m, token) => outcomes[m.Id] = await MonitorChecker.CheckAsync(m, allowPrivate, token));
        var now = DateTime.UtcNow;
        foreach (var m in monitors)
        {
            var o = outcomes[m.Id];
            Apply(m, o, now);
            // Only when a connection was made: a timeout says nothing about headers or certificates.
            if (o.MissingHeaders is not null || o.CertInvalid || m.Type == MonitorType.Http && o.Up)
                await FindingSync.ApplyAsync(db, m.OrganizationId, FindingSource.Endpoint, m.Id, m.Name, ConfigurationChecks.Endpoint(m, o.MissingHeaders, o.CertInvalid, o.Error), ct);
        }
        await db.SaveChangesAsync(ct);
    }

    private void Apply(UptimeMonitor m, CheckOutcome o, DateTime now)
    {
        var error = o.Error is { Length: > 300 } e ? e[..300] : o.Error;
        db.MonitorResults.Add(new MonitorResult { MonitorId = m.Id, OrganizationId = m.OrganizationId, Timestamp = now, Up = o.Up, LatencyMs = o.LatencyMs, Error = error });
        m.LastCheckedAt = now;
        m.LastLatencyMs = o.LatencyMs;
        m.LastError = error;
        if (o.CertExpiresAt is not null) { m.CertExpiresAt = o.CertExpiresAt; m.CertIssuer = o.CertIssuer is { Length: > 300 } i ? i[..300] : o.CertIssuer; }
        if (o.DnsAnswer is not null && o.DnsAnswer != m.DnsAnswer)
        {
            if (m.DnsAnswer is not null) m.DnsChangedAt = now;
            m.DnsAnswer = o.DnsAnswer.Length > 1000 ? o.DnsAnswer[..1000] : o.DnsAnswer;
        }
        m.ConsecutiveFailures = o.Up ? 0 : m.ConsecutiveFailures + 1;
        var status = o.Up ? MonitorStatus.Up : m.ConsecutiveFailures >= m.FailureThreshold ? MonitorStatus.Down : m.Status;
        if (status != m.Status) { m.Status = status; m.StatusSince = now; }
    }
}

public sealed class MonitorWorker(IServiceScopeFactory scopes, IOptionsMonitor<MonitoringOptions> options, WorkerStatusRegistry status, ILogger<MonitorWorker> log) : BackgroundService
{
    private const string Name = "uptime-monitor";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        status.Register(Name, options.CurrentValue.Enabled, 10);
        if (!options.CurrentValue.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        while (true)
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<MonitorRunner>().RunDueAsync(stoppingToken);
                status.Success(Name);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Uptime check cycle failed");
                status.Failure(Name, ex);
            }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) return; }
            catch (OperationCanceledException) { return; }
        }
    }
}
