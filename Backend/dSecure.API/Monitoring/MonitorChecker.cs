using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using dSecure.API.Alerting;
using dSecure.Domain;

namespace dSecure.API.Monitoring;

/// <param name="MissingHeaders">Security headers absent from an HTTP response; null when no response was received.</param>
public sealed record CheckOutcome(bool Up, double? LatencyMs, string? Error, DateTime? CertExpiresAt = null, string? CertIssuer = null, string? DnsAnswer = null,
    IReadOnlyList<string>? MissingHeaders = null, bool CertInvalid = false);

/// <summary>
/// Runs one check. Customers choose the target, so unless <c>allowPrivate</c> is set only public addresses are ever
/// contacted or reported: the server must not become a way to probe its own network.
/// </summary>
public static class MonitorChecker
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private const int MaxBody = 512 * 1024;

    public static async Task<CheckOutcome> CheckAsync(UptimeMonitor m, bool allowPrivate, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        var clock = Stopwatch.StartNew();
        try
        {
            return m.Type switch
            {
                MonitorType.Http => await HttpAsync(m, allowPrivate, clock, limit.Token),
                MonitorType.Tcp => await TcpAsync(m.Target, allowPrivate, clock, limit.Token),
                MonitorType.Ping => await PingAsync(m.Target, allowPrivate, limit.Token),
                MonitorType.Dns => await DnsAsync(m.Target, allowPrivate, clock, limit.Token),
                _ => throw new ArgumentOutOfRangeException(nameof(m), m.Type, "Unknown monitor type."),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new(false, null, "Timed out after 10 seconds.");
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or PingException or IOException)
        {
            return new(false, null, (ex.InnerException ?? ex).Message);
        }
    }

    /// <summary>host:port, with IPv6 written as [::1]:443.</summary>
    public static bool TryParseHostPort(string target, out string host, out int port)
    {
        host = ""; port = 0;
        var colon = target.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(target[(colon + 1)..], out port) || port is < 1 or > 65535) return false;
        host = target[..colon].Trim('[', ']');
        return Uri.CheckHostName(host) != UriHostNameType.Unknown;
    }

    private static async Task<IPAddress[]> ResolveAsync(string host, bool allowPrivate, CancellationToken ct)
    {
        var all = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
        var allowed = allowPrivate ? all : all.Where(OutboundPolicy.IsPublicAddress).ToArray();
        return allowed.Length > 0 ? allowed : throw new HttpRequestException($"Blocked: '{host}' does not resolve to a public address.");
    }

    private static async Task<CheckOutcome> HttpAsync(UptimeMonitor m, bool allowPrivate, Stopwatch clock, CancellationToken ct)
    {
        DateTime? expires = null;
        string? issuer = null, certProblem = null;
        using var handler = OutboundPolicy.CreateHandler(allowPrivate);
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
        {
            if (cert is System.Security.Cryptography.X509Certificates.X509Certificate2 c)
            {
                expires = c.NotAfter.ToUniversalTime();
                issuer = c.Issuer;
            }
            if (errors == SslPolicyErrors.None) return true;
            certProblem = $"Certificate problem: {errors}.";
            return false; // an invalid certificate is a failed check
        };
        using var client = new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("dSecure-Monitor/1.0");

        try
        {
            using var res = await client.GetAsync(m.Target, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)res.StatusCode;
            var error = m.ExpectedStatus is { } want
                ? status == want ? null : $"Expected HTTP {want}, got {status}."
                : status is >= 200 and < 400 ? null : $"HTTP {status}.";
            if (error is null && !string.IsNullOrEmpty(m.Keyword))
            {
                await using var stream = await res.Content.ReadAsStreamAsync(ct);
                var buffer = new byte[MaxBody];
                var read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
                if (!System.Text.Encoding.UTF8.GetString(buffer, 0, read).Contains(m.Keyword, StringComparison.OrdinalIgnoreCase))
                    error = "The response does not contain the expected text.";
            }
            var missing = new List<string>();
            if (res.RequestMessage?.RequestUri?.Scheme == "https" && !res.Headers.Contains("Strict-Transport-Security")) missing.Add("Strict-Transport-Security");
            if (!res.Headers.Contains("X-Content-Type-Options")) missing.Add("X-Content-Type-Options");
            if (res.Content.Headers.ContentType?.MediaType == "text/html" && !res.Headers.Contains("Content-Security-Policy")) missing.Add("Content-Security-Policy");
            return new(error is null, clock.Elapsed.TotalMilliseconds, error, expires, issuer, MissingHeaders: missing);
        }
        catch (HttpRequestException) when (certProblem is not null)
        {
            return new(false, null, certProblem, expires, issuer, CertInvalid: true);
        }
    }

    private static async Task<CheckOutcome> TcpAsync(string target, bool allowPrivate, Stopwatch clock, CancellationToken ct)
    {
        if (!TryParseHostPort(target, out var host, out var port)) return new(false, null, "The target must be host:port.");
        var addresses = await ResolveAsync(host, allowPrivate, ct);
        using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(addresses, port, ct);
        return new(true, clock.Elapsed.TotalMilliseconds, null);
    }

    private static async Task<CheckOutcome> PingAsync(string host, bool allowPrivate, CancellationToken ct)
    {
        var address = (await ResolveAsync(host, allowPrivate, ct))[0];
        using var ping = new Ping();
        var reply = await ping.SendPingAsync(address, Timeout, cancellationToken: ct);
        return reply.Status == IPStatus.Success ? new(true, reply.RoundtripTime, null) : new(false, null, $"Ping: {reply.Status}.");
    }

    private static async Task<CheckOutcome> DnsAsync(string host, bool allowPrivate, Stopwatch clock, CancellationToken ct)
    {
        var addresses = await ResolveAsync(host, allowPrivate, ct);
        var answer = string.Join(", ", addresses.Select(a => a.ToString()).Order(StringComparer.Ordinal).Take(20));
        return new(true, clock.Elapsed.TotalMilliseconds, null, DnsAnswer: answer);
    }
}
