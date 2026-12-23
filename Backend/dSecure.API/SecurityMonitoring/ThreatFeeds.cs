using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using dSecure.API.Admin;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.SecurityMonitoring;

/// <summary>
/// Downloads the configured public IP block lists. A feed's entries are replaced as a whole; a failed or empty download
/// keeps the previous ones.
/// </summary>
public sealed class ThreatFeeds(IServiceScopeFactory scopes, IHttpClientFactory http, IOptionsMonitor<SecurityOptions> options,
    IMemoryCache cache, WorkerStatusRegistry status, ILogger<ThreatFeeds> log) : BackgroundService
{
    public const string ClientName = "threat-feeds";
    private const string Worker = "threat-feeds";
    private const int MaxEntries = 100_000;

    /// <summary>An address or CIDR block. Blocks wider than /8 (IPv4) or /16 (IPv6) are refused: one typo must not list the internet.</summary>
    public static bool TryParseNetwork(string text, out IPNetwork network)
    {
        network = default;
        var slash = text.IndexOf('/');
        if (!IPAddress.TryParse(slash < 0 ? text : text[..slash], out var ip)) return false;
        var bits = ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        var prefix = bits;
        if (slash >= 0 && (!int.TryParse(text[(slash + 1)..], out prefix) || prefix > bits)) return false;
        if (prefix < (bits == 32 ? 8 : 16) || bits == 32 && text.Count(c => c == '.') != 3) return false;
        // IPNetwork requires the host bits to be zero.
        var bytes = ip.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var keep = Math.Clamp(prefix - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - keep));
        }
        network = new IPNetwork(new IPAddress(bytes), prefix);
        return true;
    }

    /// <summary>One entry per line; anything after ';' or '#' is a comment.</summary>
    public static List<string> Parse(string body) => body.Split('\n')
        .Select(l => l.Split(';', '#')[0].Trim().Split(' ', '\t', ',')[0])
        .Where(v => v.Length > 0 && TryParseNetwork(v, out _))
        .Distinct().Take(MaxEntries).ToList();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.CurrentValue;
        var hours = Math.Clamp(o.FeedIntervalHours, 1, 168);
        var enabled = o.Enabled && o.FeedsEnabled && o.Feeds.Count > 0;
        status.Register(Worker, enabled, hours * 3600);
        if (!enabled) return;

        using var timer = new PeriodicTimer(TimeSpan.FromHours(hours));
        do
        {
            Exception? failure = null;
            foreach (var feed in options.CurrentValue.Feeds)
            {
                try { await RefreshAsync(feed, stoppingToken); }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    failure = ex;
                    log.LogError(ex, "Refreshing threat feed {Feed} failed; its previous entries are kept", feed.Name);
                }
            }
            if (failure is null) status.Success(Worker); else status.Failure(Worker, failure);
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) return; }
            catch (OperationCanceledException) { return; }
        } while (true);
    }

    private async Task RefreshAsync(SecurityOptions.FeedSource feed, CancellationToken ct)
    {
        var client = http.CreateClient(ClientName);
        var values = Parse(await client.GetStringAsync(new Uri(feed.Url), ct));
        if (values.Count == 0) throw new InvalidOperationException("The feed contained no usable addresses.");

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.ThreatIndicators.Where(i => i.OrganizationId == null && i.Source == feed.Name).ExecuteDeleteAsync(ct);
        db.ThreatIndicators.AddRange(values.Select(v => new ThreatIndicator { Type = IndicatorType.Ip, Value = v, Source = feed.Name }));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        cache.Remove(SecurityDetector.CacheKey(null));
        log.LogInformation("Threat feed {Feed}: {Count} entries", feed.Name, values.Count);
    }
}
