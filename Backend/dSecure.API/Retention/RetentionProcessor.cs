using dSecure.API.Billing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using dSecure.Infrastructure;

namespace dSecure.API.Retention;

/// <summary>
/// Deletes logs older than each organization's retention. Runs in a transaction holding a Postgres advisory lock so several
/// API instances never clean up at once. Deletion is in small batches (by row id within one organization), so one cycle
/// never holds an unbounded amount of work; whatever is left is taken on the next cycle.
/// </summary>
public sealed class RetentionProcessor(AppDbContext db, IOptionsMonitor<RetentionOptions> options,
    IOptionsMonitor<SecurityMonitoring.SecurityOptions> security,
    IOptionsMonitor<Monitoring.MonitoringOptions> monitoring, ILogger<RetentionProcessor> log)
{
    private const long LockKey = 0x4E45584D4F4E03;

    /// <summary>Returns the number of log rows deleted.</summary>
    public async Task<long> RunCycleAsync(DateTime nowUtc, CancellationToken ct)
    {
        var o = options.CurrentValue;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var locked = (await db.Database.SqlQueryRaw<bool>("select pg_try_advisory_xact_lock({0}) as \"Value\"", LockKey).ToListAsync(ct)).Single();
        if (!locked) return 0;

        var batch = Math.Clamp(o.BatchSize, 100, 100_000);
        var maxBatches = Math.Clamp(o.MaxBatchesPerOrganization, 1, 10_000);
        var orgs = await db.Organizations.AsNoTracking().Select(x => new { x.Id, x.LogRetentionDays, x.LogRetentionMaxDays, x.Plan }).ToListAsync(ct);

        long total = 0;
        foreach (var org in orgs)
        {
            var cutoff = nowUtc.AddDays(-o.EffectiveLogDays(org.LogRetentionDays, PlanCatalog.RetentionCap(org.Plan, org.LogRetentionMaxDays)));
            for (var i = 0; i < maxBatches; i++)
            {
                var deleted = await db.Database.ExecuteSqlRawAsync(
                    "DELETE FROM logs WHERE ctid IN (SELECT ctid FROM logs WHERE \"OrganizationId\" = {0} AND \"Timestamp\" < {1} LIMIT {2})",
                    [org.Id, cutoff, batch], ct);
                total += deleted;
                if (deleted < batch) break;
            }
        }

        // Host readings are pruned for everyone by one rule (they are small and numeric; there is no per-organization choice yet).
        var infraCutoff = nowUtc.AddDays(-Math.Clamp(o.InfraSampleDays, 1, 3650));
        for (var i = 0; i < Math.Max(maxBatches, 1); i++)
        {
            var deleted = await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM infra_samples WHERE ctid IN (SELECT ctid FROM infra_samples WHERE \"Timestamp\" < {0} LIMIT {1})", [infraCutoff, batch], ct);
            total += deleted;
            if (deleted < batch) break;
        }

        var securityCutoff = nowUtc.AddDays(-Math.Clamp(security.CurrentValue.EventDays, 1, 3650));
        total += await db.SecurityEvents.Where(e => e.LastSeen < securityCutoff).ExecuteDeleteAsync(ct);

        var checkCutoff = nowUtc.AddDays(-Math.Clamp(monitoring.CurrentValue.RetentionDays, 1, 3650));
        total += await db.MonitorResults.Where(r => r.Timestamp < checkCutoff).ExecuteDeleteAsync(ct);

        await tx.CommitAsync(ct);
        if (total > 0) log.LogInformation("Log retention removed {Count} rows", total);
        return total;
    }
}
