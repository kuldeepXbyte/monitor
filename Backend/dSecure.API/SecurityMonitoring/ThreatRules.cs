using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using dSecure.Domain;

namespace dSecure.API.SecurityMonitoring;

/// <summary>
/// Something a rule noticed. A rule with a <see cref="Threshold"/> counts attempts quietly (Info) and raises itself to
/// <see cref="ThresholdSeverity"/> once that many are seen inside its time bucket.
/// </summary>
public sealed record Finding(
    string Rule, SecurityCategory Category, SecuritySeverity Severity, string Title, string? Evidence, string? SourceIp, string? Resource,
    Guid? ApplicationId, string? TraceId, DateTime At, int BucketMinutes = 60, int Threshold = 0,
    SecuritySeverity ThresholdSeverity = SecuritySeverity.High, string? ThresholdTitle = null);

/// <summary>
/// The built-in detection rules: pure functions over telemetry. The input is attacker-controlled, so every pattern is
/// non-backtracking and every text is cut to <see cref="MaxText"/> characters first.
/// </summary>
public static class ThreatRules
{
    private const int MaxText = 4000;
    private const int MaxEvidence = 500;
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
    private static Regex R(string pattern) => new(pattern, Options);

    private sealed record Signature(string Rule, SecurityCategory Category, SecuritySeverity Severity, string Title, Regex Pattern);

    /// <summary>Matched against request URLs and log messages.</summary>
    private static readonly Signature[] Text =
    [
        new("sqli", SecurityCategory.SqlInjection, SecuritySeverity.High, "SQL injection attempt",
            R(@"'\s*(or|and)\s+'?\d+'?\s*=\s*'?\d+|union(\s|/\*.*?\*/)+(all\s+)?select\s|;\s*(drop|truncate)\s+table|information_schema\.|xp_cmdshell|waitfor\s+delay\s+'|\b(sleep|pg_sleep|benchmark)\s*\(\s*\d+")),
        new("xss", SecurityCategory.Xss, SecuritySeverity.High, "Cross-site scripting attempt",
            R(@"<\s*script\b|javascript\s*:\s*[a-z(]|<\s*(img|svg|body|iframe)\b[^>]*\bon(error|load)\s*=|document\.cookie")),
        new("traversal", SecurityCategory.MaliciousRequest, SecuritySeverity.High, "Path traversal attempt",
            R(@"(\.\./|\.\.\\){2,}|/etc/(passwd|shadow)\b|[/\\]windows[/\\]win\.ini")),
        new("jndi", SecurityCategory.MaliciousRequest, SecuritySeverity.Critical, "Remote code execution probe (JNDI)", R(@"\$\{jndi:")),
        new("cmdi", SecurityCategory.MaliciousRequest, SecuritySeverity.High, "Command injection attempt",
            R(@"(;|\||&&)\s*(wget|curl)\s+https?://|(;|\|)\s*cat\s+/etc/|/bin/(ba)?sh\s+-[ci]\b")),
        new("privesc", SecurityCategory.PrivilegeEscalation, SecuritySeverity.High, "Privilege change detected",
            R(@"\busermod\b.*\s-[a-z]*G\s+(sudo|wheel|root|admin)|added\s.{0,80}to\s(the\s)?'?(sudo|wheel|domain admins|administrators)'?\s(group)?|event\s?id[:= ]+(4728|4732|4756)\b|privilege escalation")),
        new("ransomware", SecurityCategory.Ransomware, SecuritySeverity.Critical, "Ransomware behaviour indicator",
            R(@"vssadmin(\.exe)?\s+delete\s+shadows|wbadmin\s+delete\s+(catalog|systemstatebackup)|shadowcopy\s+delete|bcdedit.{0,60}recoveryenabled\s+no|\.(wncry|lockbit|locky|ryuk)\b|(how_to_decrypt|decrypt_instructions|readme_for_decrypt)")),
        new("malware", SecurityCategory.Malware, SecuritySeverity.Critical, "Malware indicator",
            R(@"\b(mimikatz|xmrig|meterpreter|cobalt\s?strike|lazagne)\b|stratum\+(tcp|ssl)://")),
    ];

    private static readonly Regex SensitivePath = R(@"(^|/)(\.env|\.git/|\.aws/|wp-login\.php|wp-admin|phpmyadmin|\.htpasswd|web\.config|actuator/(env|heapdump))");
    private static readonly Regex ScannerAgent = R(@"\b(sqlmap|nikto|nmap|masscan|nuclei|acunetix|zgrab|dirbuster|gobuster|wpscan)\b");
    private static readonly Regex FailedLogin = R(@"(failed (password|login|sign[- ]?in)|(login|sign[- ]?in|authentication) (attempt )?failed|invalid (password|credentials)|incorrect password)");
    private static readonly Regex Denied = R(@"\b(unauthori[sz]ed access|access denied|permission denied)\b");
    private static readonly Regex LoginRoute = R(@"(log[-_]?in|sign[-_]?in|/auth/token|/oauth/token|/session)\b");
    private static readonly Regex Ipv4 = R(@"\b(\d{1,3}\.){3}\d{1,3}\b");
    private static readonly Regex MalwareProcess = R(@"^(xmrig|minerd|cpuminer|kinsing|kdevtmpfsi|mimikatz|lazagne|meterpreter)(\.exe)?$");

    // Secrets, both as found (to report them) and to mask them in stored evidence.
    private static readonly Regex KeyValueSecret = R(@"\b(password|passwd|pwd|secret|client_secret|access_token|refresh_token|token|api[-_]?key|authorization|cookie)(""?\s*[:=]\s*""?)((bearer|basic)\s+)?[^\s""&,;]{3,}");
    private static readonly Regex OtherSecret = R(@"\bbearer\s+[a-z0-9._~+/=-]{16,}|\beyJ[a-z0-9_-]{8,}\.[a-z0-9_-]{8,}\.[a-z0-9_-]+|\bAKIA[0-9A-Z]{16}\b|\bnxm_[a-z0-9_-]{16,}|-----BEGIN [A-Z ]*PRIVATE KEY-----.*");
    private static readonly Regex UrlPassword = R(@"://[^/\s:@]+:[^/\s@]+@");

    public static string Redact(string text) =>
        UrlPassword.Replace(OtherSecret.Replace(KeyValueSecret.Replace(text, "$1$2***"), "***"), "://***@");

    private static string Evidence(string text)
    {
        var clean = Redact(Cut(text));
        return clean.Length <= MaxEvidence ? clean : clean[..MaxEvidence];
    }

    private static string Cut(string? s) => s is null ? "" : s.Length <= MaxText ? s : s[..MaxText];

    /// <summary>URL-decodes twice (double encoding is a common way around filters).</summary>
    private static string Decode(string s) => Uri.UnescapeDataString(Uri.UnescapeDataString(s.Replace('+', ' ')));

    public static IPAddress? ParseIp(string? s) =>
        s is { Length: > 0 and <= 64 } && IPAddress.TryParse(s.Trim(), out var ip) && (s.Contains('.') || s.Contains(':'))
            ? (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip) : null;

    private static Dictionary<string, string> Attributes(string? json)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(json)) return map;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
            foreach (var p in doc.RootElement.EnumerateObject())
                map[p.Name] = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()! : p.Value.GetRawText();
        }
        catch (JsonException) { /* not an object we understand: the message is still inspected */ }
        return map;
    }

    private static string? First(Dictionary<string, string> a, params string[] keys)
    {
        foreach (var k in keys) if (a.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
        return null;
    }

    private static readonly string[] ClientIpKeys = ["client.address", "http.client_ip", "net.sock.peer.addr", "net.peer.ip", "source.address", "ClientIp", "ClientIP", "RemoteIpAddress", "SourceIp", "ip"];

    public static string? ClientIp(string? attributesJson) => ParseIp(First(Attributes(attributesJson), ClientIpKeys))?.ToString();

    public static IEnumerable<Finding> InspectLog(LogEntry e)
    {
        var message = Cut(e.Message);
        var props = Attributes(e.PropertiesJson);
        var url = First(props, "RequestPath", "url.full", "url.path", "path", "url");
        var haystack = url is null ? message : $"{message}\n{Decode(Cut(url))}";

        var ip = ParseIp(First(props, ClientIpKeys))?.ToString();
        var authFailure = FailedLogin.IsMatch(haystack);
        var denied = Denied.IsMatch(haystack);
        // Only for sign-in and access messages is an address in the text taken to be the caller's.
        if (ip is null && (authFailure || denied) && Ipv4.Match(message) is { Success: true } m) ip = ParseIp(m.Value)?.ToString();
        var who = ip ?? e.Service ?? e.Host ?? "unknown source";

        foreach (var s in Text)
            if (s.Pattern.IsMatch(haystack))
                yield return new(s.Rule, s.Category, s.Severity, s.Title, Evidence(haystack), ip, e.Service ?? e.Host, e.ApplicationId, e.TraceId, e.Timestamp);

        if (authFailure)
            yield return BruteForce(who, ip, Evidence(message), e.Service ?? e.Host, e.ApplicationId, e.TraceId, e.Timestamp);
        else if (denied)
            yield return new("denied", SecurityCategory.UnauthorizedAccess, SecuritySeverity.Low, "Access denied", Evidence(message), ip, e.Service ?? e.Host,
                e.ApplicationId, e.TraceId, e.Timestamp, 10, 20, SecuritySeverity.High, $"Repeated denied access from {who}");

        if (KeyValueSecret.IsMatch(message) && !message.Contains("***") || OtherSecret.IsMatch(message))
            yield return new("secret-in-log", SecurityCategory.Vulnerability, SecuritySeverity.Medium, "Secret written to logs", Evidence(message), null,
                e.Service ?? e.Host, e.ApplicationId, e.TraceId, e.Timestamp, 24 * 60);
    }

    private static Finding BruteForce(string who, string? ip, string evidence, string? resource, Guid app, string? trace, DateTime at) =>
        new("brute-force", SecurityCategory.BruteForce, SecuritySeverity.Info, $"Failed sign-in from {who}", evidence, ip, resource, app, trace, at,
            10, 10, SecuritySeverity.High, $"Brute force: repeated failed sign-ins from {who}");

    public static IEnumerable<Finding> InspectSpan(SpanRecord s)
    {
        var a = Attributes(s.AttributesJson);
        if (s.Kind == 3) // outbound call
        {
            var target = First(a, "url.full", "http.url");
            if (target is not null && Uri.TryCreate(target, UriKind.Absolute, out var u) && u.Scheme == "http" && u.Host.Contains('.')
                && ParseIp(u.Host) is null && !u.Host.EndsWith(".local") && !u.Host.EndsWith(".internal") && !u.Host.EndsWith(".svc.cluster.local"))
                yield return new("plain-http", SecurityCategory.Vulnerability, SecuritySeverity.Medium, $"Unencrypted call to {u.Host}",
                    Evidence($"{u.Scheme}://{u.Host}{u.AbsolutePath}"), null, s.Service, s.ApplicationId, s.TraceId, s.StartTime, 24 * 60);
            yield break;
        }
        if (s.Kind != 2) yield break; // only incoming requests are attacker-controlled

        var path = First(a, "url.path", "http.target", "url.full", "http.url");
        var query = First(a, "url.query");
        if (path is null) yield break;
        var url = Decode(Cut(query is null ? path : $"{path}?{query.TrimStart('?')}"));
        var ip = ParseIp(First(a, ClientIpKeys))?.ToString();
        var status = int.TryParse(First(a, "http.response.status_code", "http.status_code"), out var c) ? c : 0;
        var who = ip ?? "unknown source";
        var request = Evidence($"{First(a, "http.request.method", "http.method")} {url} -> {status}".Trim());
        Finding New(string rule, SecurityCategory cat, SecuritySeverity sev, string title) =>
            new(rule, cat, sev, title, request, ip, s.Service, s.ApplicationId, s.TraceId, s.StartTime);

        foreach (var sig in Text)
            if (sig.Category is SecurityCategory.SqlInjection or SecurityCategory.Xss or SecurityCategory.MaliciousRequest && sig.Pattern.IsMatch(url))
                yield return New(sig.Rule, sig.Category, sig.Severity, sig.Title);
        if (SensitivePath.IsMatch(url))
            yield return New("sensitive-path", SecurityCategory.MaliciousRequest, status is >= 200 and < 300 ? SecuritySeverity.Critical : SecuritySeverity.Low,
                status is >= 200 and < 300 ? "Sensitive file or admin page was served" : "Probe for sensitive files");
        if (First(a, "user_agent.original", "http.user_agent") is { } agent && ScannerAgent.IsMatch(Cut(agent)))
            yield return New("scanner", SecurityCategory.SuspiciousActivity, SecuritySeverity.Medium, $"Security scanner traffic from {who}");

        if (status is 401 or 403 or 400 or 422 && LoginRoute.IsMatch(path))
            yield return BruteForce(who, ip, request, s.Service, s.ApplicationId, s.TraceId, s.StartTime);
        else if (status is 401 or 403)
            yield return New("denied-requests", SecurityCategory.UnauthorizedAccess, SecuritySeverity.Info, $"Refused request from {who}")
                with { BucketMinutes = 10, Threshold = 20, ThresholdTitle = $"Repeated refused requests from {who}" };
        else if (status == 404 && ip is not null)
            yield return New("not-found", SecurityCategory.SuspiciousActivity, SecuritySeverity.Info, $"Unknown page requested by {who}")
                with { BucketMinutes = 10, Threshold = 30, ThresholdSeverity = SecuritySeverity.Medium, ThresholdTitle = $"Endpoint scanning from {who}" };
        else if (status >= 500 && ip is not null)
            yield return New("server-errors", SecurityCategory.SuspiciousActivity, SecuritySeverity.Info, $"Server error for {who}")
                with { BucketMinutes = 10, Threshold = 20, ThresholdSeverity = SecuritySeverity.Medium, ThresholdTitle = $"Requests from {who} keep causing server errors" };
    }

    public static IEnumerable<Finding> InspectHost(string hostName, Guid applicationId, IReadOnlyList<ProcessInfo> processes, IReadOnlySet<string> blockedProcesses, DateTime at)
    {
        foreach (var name in processes.Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var known = MalwareProcess.IsMatch(name);
            var listed = blockedProcesses.Contains(name.ToLowerInvariant());
            if (known || listed)
                yield return new(known ? "malware-process" : "listed-process", SecurityCategory.Malware, SecuritySeverity.Critical,
                    $"{(known ? "Known malicious" : "Blocked")} process '{name}' on {hostName}", name, null, hostName, applicationId, null, at, 24 * 60);
        }
    }
}
