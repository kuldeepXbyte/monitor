using Microsoft.Extensions.Options;

namespace NexGuard.API.Alerting;

/// <summary>Runs <see cref="AlertEvaluator"/> on a fixed interval. A failed cycle is logged and the loop continues.</summary>
public sealed class AlertWorker(IServiceScopeFactory scopes, IOptions<AlertOptions> options, ILogger<AlertWorker> log, Admin.WorkerStatusRegistry status) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Clamp(options.Value.IntervalSeconds, 5, 3600));
        status.Register("alert-evaluator", options.Value.Enabled, (int)interval.TotalSeconds);
        if (!options.Value.Enabled) { log.LogInformation("Alert evaluation is disabled (Alerts:Enabled=false)."); return; }
        using var timer = new PeriodicTimer(interval);
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<AlertEvaluator>().RunCycleAsync(stoppingToken);
                status.Success("alert-evaluator");
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Alert evaluation cycle failed");
                status.Failure("alert-evaluator", ex);
            }
        } while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer t, CancellationToken ct)
    {
        try { return await t.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { return false; }
    }
}
