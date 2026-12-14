using System.Net;
using System.Net.Sockets;

namespace NexGuard.API.Alerting;

/// <summary>
/// SSRF protection for notification webhooks. Users choose the destination URL, so the server must not be
/// usable to reach internal services (loopback, private ranges, link-local/cloud metadata addresses).
/// The enforcement point is <see cref="CreateHandler"/>: it resolves the host and connects only to approved
/// addresses, so a hostname that later resolves to an internal address (DNS rebinding) is blocked too.
/// </summary>
public static class OutboundPolicy
{
    public static bool IsPublicAddress(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return !(b[0] == 0                                   // 0.0.0.0/8
                || b[0] == 10                                    // private
                || (b[0] == 100 && b[1] is >= 64 and <= 127)     // carrier-grade NAT
                || b[0] == 127                                   // loopback
                || (b[0] == 169 && b[1] == 254)                  // link-local, incl. cloud metadata 169.254.169.254
                || (b[0] == 172 && b[1] is >= 16 and <= 31)      // private
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)       // IETF protocol assignments
                || (b[0] == 192 && b[1] == 168)                  // private
                || (b[0] == 198 && b[1] is 18 or 19)             // benchmarking
                || b[0] >= 224);                                 // multicast, reserved, broadcast
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = ip.GetAddressBytes();
            return !(IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.IPv6None) || ip.Equals(IPAddress.IPv6Any)
                || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast
                || (b[0] & 0xFE) == 0xFC                         // unique local fc00::/7
                || (b[0] == 0x20 && b[1] == 0x02)                // 6to4 (embeds an IPv4 address)
                || (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)); // NAT64 64:ff9b::/96
        }

        return false; // unknown address family: refuse
    }

    /// <summary>Returns an error message, or null when the URL is acceptable as a webhook destination.</summary>
    public static string? ValidateUrl(string url, bool allowPrivate, out Uri? uri)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri) || uri.Scheme is not ("http" or "https"))
        { uri = null; return "URL must be an absolute http(s) URL."; }
        if (!string.IsNullOrEmpty(uri.UserInfo)) { uri = null; return "URL must not contain credentials."; }

        // Early, friendly rejection of obvious internal targets. The connect-time check in CreateHandler is what enforces it.
        if (!allowPrivate)
        {
            var host = uri.Host;
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
                || (IPAddress.TryParse(host.Trim('[', ']'), out var ip) && !IsPublicAddress(ip)))
            { uri = null; return "URL points at a private or loopback address, which is not allowed."; }
        }
        return null;
    }

    public static SocketsHttpHandler CreateHandler(bool allowPrivate) => new()
    {
        AllowAutoRedirect = false,   // a redirect could point at an internal address
        UseProxy = false,            // a proxy would hide the real destination from the connect callback
        ConnectTimeout = TimeSpan.FromSeconds(5),
        ConnectCallback = async (ctx, ct) =>
        {
            var host = ctx.DnsEndPoint.Host;
            var all = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, ct);
            var allowed = allowPrivate ? all : all.Where(IsPublicAddress).ToArray();
            if (allowed.Length == 0) throw new HttpRequestException($"Blocked: '{host}' does not resolve to a public address.");

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(allowed, ctx.DnsEndPoint.Port, ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch { socket.Dispose(); throw; }
        },
    };
}
