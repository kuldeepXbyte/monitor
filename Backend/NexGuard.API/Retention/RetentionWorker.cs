using Microsoft.Extensions.Options;

namespace NexGuard.API.Retention;

/// <summary>Runs <see cref="RetentionProcessor"/> on a fixed interval (and once at start). A failed cycle is logged and the loop continues.</summary>
public sealed class RetentionWorker(IServiceScopeFactory scopes, IOptionsMonitor<RetentionOptions> options, ILogger<RetentionWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.CurrentValue.Enabled) { log.LogInformation("Log retention is disabled (Retention:Enabled=false)."); return; }
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Clamp(options.CurrentValue.IntervalMinutes, 1, 24 * 60)));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<RetentionProcessor>().RunCycleAsync(DateTime.UtcNow, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Log retention cycle failed");
            }
        } while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer t, CancellationToken ct)
    {
        try { return await t.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { return false; }
    }
}
