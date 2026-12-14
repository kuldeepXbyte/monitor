using Microsoft.Extensions.Options;

namespace NexGuard.API.Email;

/// <summary>Runs <see cref="EmailProcessor"/> on a fixed interval. A failed cycle is logged and the loop continues.</summary>
public sealed class EmailWorker(IServiceScopeFactory scopes, IOptionsMonitor<EmailOptions> options, IEmailTransport transport, ILogger<EmailWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Email delivery cycle failed");
            }
        } while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer t, CancellationToken ct)
    {
        try { return await t.WaitForNextTickAsync(ct); } catch (OperationCanceledException) { return false; }
    }
}
