using Microsoft.Extensions.Options;

namespace NexGuard.API.Email;

/// <summary>Runs <see cref="EmailProcessor"/> on a fixed interval. A failed cycle is logged and the loop continues.</summary>
public sealed class EmailWorker(IServiceScopeFactory scopes, IOptionsMonitor<EmailOptions> options, IEmailTransport transport, ILogger<EmailWorker> log, Admin.WorkerStatusRegistry status) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        status.Register("email-sender", options.CurrentValue.Enabled, Math.Clamp(options.CurrentValue.IntervalSeconds, 2, 3600));
        if (!options.CurrentValue.Enabled) { log.LogInformation("Email delivery is disabled (Email:Enabled=false)."); return; }
        if (!transport.IsConfigured)
            log.LogWarning("SMTP is not configured (Email:Smtp:Host / FromAddress). Emails are queued and will be sent once it is.");

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(options.CurrentValue.IntervalSeconds, 2, 3600)));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<EmailProcessor>().RunCycleAsync(stoppingToken);
                status.Success("email-sender");
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Email delivery cycle failed");
                status.Failure("email-sender", ex);
            }
        } while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer t, CancellationToken ct)
    {
        try { return await t.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { return false; }
    }
}
