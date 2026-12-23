using Microsoft.EntityFrameworkCore;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Vulnerabilities;

public sealed record Found(string Fingerprint, SecuritySeverity Severity, string Title, string Detail, string Remediation);

public static class FindingSync
{
    private static readonly TimeSpan Touch = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Makes the findings of one source match what is wrong now: new ones are added, fixed ones are resolved, returning
    /// ones reopen. The caller saves.
    /// </summary>
    public static async Task ApplyAsync(AppDbContext db, Guid organizationId, FindingSource source, Guid sourceId, string sourceName, IReadOnlyCollection<Found> current, CancellationToken ct)
    {
        var existing = await db.VulnerabilityFindings.Where(f => f.OrganizationId == organizationId && f.Source == source && f.SourceId == sourceId)
            .ToDictionaryAsync(f => f.Fingerprint, ct);
        var now = DateTime.UtcNow;
        var seen = new HashSet<string>();
        foreach (var found in current)
        {
            var fingerprint = Cut(found.Fingerprint, 300);
            if (!seen.Add(fingerprint)) continue;
            if (!existing.TryGetValue(fingerprint, out var f))
            {
                f = new VulnerabilityFinding { OrganizationId = organizationId, Source = source, SourceId = sourceId, Fingerprint = fingerprint, LastSeenAt = now };
                db.VulnerabilityFindings.Add(f);
            }
            if (f.Status == FindingStatus.Resolved) { f.Status = FindingStatus.Open; f.ResolvedAt = null; }
            f.SourceName = Cut(sourceName, 200);
            f.Title = Cut(found.Title, 300);
            f.Severity = found.Severity;
            f.Detail = Cut(found.Detail, 1000);
            f.Remediation = Cut(found.Remediation, 500);
            if (now - f.LastSeenAt > Touch) f.LastSeenAt = now; // hosts report every few seconds: do not rewrite rows each time
        }
        foreach (var f in existing.Values.Where(f => f.Status == FindingStatus.Open && !seen.Contains(f.Fingerprint)))
        {
            f.Status = FindingStatus.Resolved;
            f.ResolvedAt = now;
        }
    }

    private static string Cut(string s, int max) => s.Length > max ? s[..max] : s;
}

/// <summary>Weaknesses that can be read from what hosts and monitors already report.</summary>
public static class ConfigurationChecks
{
    private static readonly Dictionary<int, (SecuritySeverity Severity, string What, string Fix)> RiskyPorts = new()
    {
        [21] = (SecuritySeverity.Medium, "FTP (sends passwords unencrypted)", "Use SFTP or FTPS, or close the port."),
        [23] = (SecuritySeverity.High, "Telnet (sends passwords unencrypted)", "Disable Telnet and use SSH."),
        [445] = (SecuritySeverity.Medium, "SMB file sharing", "Block it at the firewall unless it is needed on a private network."),
        [1433] = (SecuritySeverity.High, "SQL Server", "Bind the database to a private address or restrict it with a firewall."),
        [2375] = (SecuritySeverity.Critical, "the Docker API without TLS (full control of the server)", "Disable the TCP socket, or require TLS client certificates."),
        [3306] = (SecuritySeverity.High, "MySQL/MariaDB", "Bind the database to a private address or restrict it with a firewall."),
        [3389] = (SecuritySeverity.Medium, "Remote Desktop", "Reach it through a VPN, or restrict it by source address."),
        [5432] = (SecuritySeverity.High, "PostgreSQL", "Bind the database to a private address or restrict it with a firewall."),
        [5900] = (SecuritySeverity.High, "VNC", "Reach it through a VPN or SSH tunnel."),
        [6379] = (SecuritySeverity.Critical, "Redis", "Bind Redis to localhost and require a password."),
        [9200] = (SecuritySeverity.High, "Elasticsearch", "Enable authentication and restrict it with a firewall."),
        [11211] = (SecuritySeverity.High, "Memcached", "Bind it to localhost."),
        [27017] = (SecuritySeverity.High, "MongoDB", "Enable authentication and restrict it with a firewall."),
    };

    /// <param name="listeningPorts">TCP ports listening on a non-loopback address, as the agent reports them.</param>
    public static List<Found> Host(IReadOnlyList<int> listeningPorts) =>
        listeningPorts.Distinct().Where(RiskyPorts.ContainsKey).Select(port =>
        {
            var (severity, what, fix) = RiskyPorts[port];
            return new Found($"port:{port}", severity, $"Port {port} is open: {what}",
                $"The server is listening on port {port} on a network address. Whether it is reachable from the internet depends on your firewall.", fix);
        }).ToList();

    public static List<Found> Endpoint(UptimeMonitor m, IReadOnlyList<string>? missingHeaders, bool certificateInvalid, string? error)
    {
        var found = new List<Found>();
        if (m.Type == MonitorType.Http && m.Target.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            found.Add(new("plain-http", SecuritySeverity.Medium, "The address is served over unencrypted HTTP",
                $"{m.Target} does not use HTTPS, so traffic can be read or changed on the way.", "Serve it over HTTPS and redirect HTTP to it."));
        if (certificateInvalid)
            found.Add(new("cert-invalid", SecuritySeverity.High, "The TLS certificate is not valid", error ?? "", "Install a certificate issued for this host name by a trusted authority."));
        else if (m.CertExpiresAt is { } expires && expires - DateTime.UtcNow < TimeSpan.FromDays(21))
        {
            var days = (int)Math.Floor((expires - DateTime.UtcNow).TotalDays);
            found.Add(new("cert-expiring", days < 7 ? SecuritySeverity.High : SecuritySeverity.Medium, "The TLS certificate expires soon",
                $"It expires on {expires:yyyy-MM-dd} ({days} days).", "Renew the certificate and check that automatic renewal works."));
        }
        foreach (var header in missingHeaders ?? [])
            found.Add(new($"header:{header}", SecuritySeverity.Low, $"Security header missing: {header}",
                $"Responses from {m.Target} do not send {header}.", $"Configure the web server or application to send {header}."));
        return found;
    }
}
