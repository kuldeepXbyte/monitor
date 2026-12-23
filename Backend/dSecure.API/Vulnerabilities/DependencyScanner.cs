using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using dSecure.API.Admin;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Vulnerabilities;

public sealed class VulnerabilityOptions
{
    public const string Section = "Vulnerabilities";
    /// <summary>When true, package names and versions are sent to <see cref="OsvUrl"/> to look up known vulnerabilities.</summary>
    public bool Enabled { get; set; } = true;
    public string OsvUrl { get; set; } = "https://api.osv.dev";
}

/// <summary>Looks up known vulnerabilities (CVE/GHSA) in the public OSV database (osv.dev).</summary>
public sealed class DependencyScanner(AppDbContext db, IHttpClientFactory http, IOptionsMonitor<VulnerabilityOptions> options, ILogger<DependencyScanner> log)
{
    public const string ClientName = "osv";
    private const int BatchSize = 500, MaxAdvisories = 200;

    /// <summary>Scans and records the outcome on the manifest and its findings, and saves. A lookup failure is stored, not thrown.</summary>
    public async Task ScanAsync(DependencyManifest manifest, CancellationToken ct)
    {
        if (!options.CurrentValue.Enabled)
        {
            manifest.ScanError = "Vulnerability lookup is turned off on this server.";
            await db.SaveChangesAsync(ct);
            return;
        }
        try
        {
            var packages = JsonSerializer.Deserialize<List<PackageRef>>(manifest.PackagesJson) ?? [];
            var found = await LookUpAsync(packages, ct);
            await FindingSync.ApplyAsync(db, manifest.OrganizationId, FindingSource.Dependency, manifest.Id, manifest.FileName, found, ct);
            manifest.ScanError = null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            // Keep the old findings: a failed lookup says nothing about whether they are fixed.
            log.LogWarning(ex, "Vulnerability lookup failed for manifest {ManifestId}", manifest.Id);
            manifest.ScanError = "The vulnerability database could not be reached. It will be tried again.";
        }
        manifest.ScannedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private async Task<List<Found>> LookUpAsync(List<PackageRef> packages, CancellationToken ct)
    {
        var client = http.CreateClient(ClientName);
        var baseUrl = options.CurrentValue.OsvUrl.TrimEnd('/');
        var hits = new List<(PackageRef Package, string Id)>();
        foreach (var batch in packages.Chunk(BatchSize))
        {
            var body = new { queries = batch.Select(p => new { package = new { name = p.Name, ecosystem = p.Ecosystem }, version = p.Version }) };
            using var res = await client.PostAsJsonAsync($"{baseUrl}/v1/querybatch", body, ct);
            res.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var index = 0;
            foreach (var result in doc.RootElement.GetProperty("results").EnumerateArray())
            {
                if (index < batch.Length && result.TryGetProperty("vulns", out var vulns))
                    foreach (var v in vulns.EnumerateArray()) hits.Add((batch[index], v.GetProperty("id").GetString()!));
                index++;
            }
        }

        var advisories = new Dictionary<string, JsonDocument>();
        try
        {
            foreach (var id in hits.Select(h => h.Id).Distinct().Take(MaxAdvisories))
                advisories[id] = JsonDocument.Parse(await client.GetStringAsync($"{baseUrl}/v1/vulns/{Uri.EscapeDataString(id)}", ct));
            return hits.Select(h => Describe(h.Package, h.Id, advisories.GetValueOrDefault(h.Id)?.RootElement)).ToList();
        }
        finally
        {
            foreach (var d in advisories.Values) d.Dispose();
        }
    }

    private static Found Describe(PackageRef p, string id, JsonElement? advisory)
    {
        var severity = SecuritySeverity.Medium; // when the database gives no rating
        string? summary = null, cve = null, fixedIn = null;
        if (advisory is { } a)
        {
            summary = a.TryGetProperty("summary", out var s) ? s.GetString() : null;
            if (a.TryGetProperty("aliases", out var aliases))
                cve = aliases.EnumerateArray().Select(x => x.GetString()).FirstOrDefault(x => x!.StartsWith("CVE-", StringComparison.Ordinal));
            if (a.TryGetProperty("database_specific", out var specific) && specific.TryGetProperty("severity", out var rated))
                severity = rated.GetString()?.ToUpperInvariant() switch
                {
                    "CRITICAL" => SecuritySeverity.Critical, "HIGH" => SecuritySeverity.High, "LOW" => SecuritySeverity.Low, _ => SecuritySeverity.Medium,
                };
            if (a.TryGetProperty("affected", out var affected))
                fixedIn = affected.EnumerateArray()
                    .Where(x => x.TryGetProperty("package", out var pkg) && string.Equals(pkg.GetProperty("name").GetString(), p.Name, StringComparison.OrdinalIgnoreCase) && x.TryGetProperty("ranges", out _))
                    .SelectMany(x => x.GetProperty("ranges").EnumerateArray())
                    .SelectMany(r => r.GetProperty("events").EnumerateArray())
                    .Select(e => e.TryGetProperty("fixed", out var f) ? f.GetString() : null)
                    .LastOrDefault(f => f is not null);
        }
        var name = cve ?? id;
        return new($"{p.Name}@{p.Version}:{id}", severity, $"{p.Name} {p.Version}: {name}",
            $"{summary ?? "Known vulnerability."} (advisory {id})",
            fixedIn is null ? $"Check advisory {id} for a fixed version or a workaround." : $"Upgrade {p.Name} to {fixedIn} or later.");
    }
}

/// <summary>Rescans every manifest once a day, so newly published vulnerabilities appear without a new upload.</summary>
public sealed class VulnerabilityWorker(IServiceScopeFactory scopes, IOptionsMonitor<VulnerabilityOptions> options, WorkerStatusRegistry status, ILogger<VulnerabilityWorker> log) : BackgroundService
{
    private const string Name = "vulnerability-scan";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        status.Register(Name, options.CurrentValue.Enabled, 3600);
        if (!options.CurrentValue.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (true)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var scanner = scope.ServiceProvider.GetRequiredService<DependencyScanner>();
                var due = DateTime.UtcNow.AddHours(-24);
                var retry = DateTime.UtcNow.AddHours(-1);
                foreach (var m in await db.DependencyManifests.Where(m => m.ScannedAt == null || m.ScannedAt < due || m.ScanError != null && m.ScannedAt < retry)
                    .OrderBy(m => m.ScannedAt).Take(100).ToListAsync(stoppingToken))
                    await scanner.ScanAsync(m, stoppingToken);
                status.Success(Name);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Daily vulnerability scan failed");
                status.Failure(Name, ex);
            }
            try { if (!await timer.WaitForNextTickAsync(stoppingToken)) return; }
            catch (OperationCanceledException) { return; }
        }
    }
}
