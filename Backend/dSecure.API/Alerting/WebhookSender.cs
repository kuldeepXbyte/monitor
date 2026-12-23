using System.Net.Http.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using dSecure.Domain;

namespace dSecure.API.Alerting;

/// <summary>Delivers an alert notification to one channel. Throws on any failure so callers can record and retry.</summary>
public sealed class WebhookSender(IHttpClientFactory httpFactory, IDataProtectionProvider dataProtection, IOptions<AlertOptions> options)
{
    public const string ClientName = "alert-webhook";
    /// <summary>Data Protection purpose for channel URLs. Changing it makes every stored URL undecryptable.</summary>
    public const string ProtectorPurpose = "dSecure.NotificationChannel.Url.v1";

    private readonly IDataProtector _protector = dataProtection.CreateProtector(ProtectorPurpose);

    public string Protect(string url) => _protector.Protect(url);
    public string Unprotect(string value) => _protector.Unprotect(value);

    public async Task SendAsync(NotificationChannel channel, AlertEvent ev, CancellationToken ct)
    {
        var url = _protector.Unprotect(channel.ProtectedUrl);
        await PostAsync(channel.Type, url, Payload(channel.Type, ev, options.Value.PublicUrl), ct);
    }

    public Task SendTestAsync(NotificationChannel channel, CancellationToken ct) =>
        PostAsync(channel.Type, _protector.Unprotect(channel.ProtectedUrl),
            channel.Type == ChannelType.Webhook
                ? new { @event = "test", message = "dSecure test notification" }
                : new { text = "dSecure test notification: this channel is working." }, ct);

    private async Task PostAsync(ChannelType type, string url, object payload, CancellationToken ct)
    {
        using var res = await httpFactory.CreateClient(ClientName).PostAsJsonAsync(url, payload, ct);
        if (!res.IsSuccessStatusCode)
            throw new HttpRequestException($"{type} endpoint answered HTTP {(int)res.StatusCode}.");
    }

    internal static object Payload(ChannelType type, AlertEvent ev, string? publicUrl)
    {
        var state = ev.Kind switch { AlertEventKind.Fired => "FIRING", AlertEventKind.Escalated => "ESCALATED", _ => "RESOLVED" };
        var text = $"[{state}] [{ev.Severity}] {ev.RuleName}: {ev.Message}" + (string.IsNullOrWhiteSpace(publicUrl) ? "" : $" {publicUrl.TrimEnd('/')}/incidents");
        if (type is ChannelType.Slack or ChannelType.Teams) return new { text };
        return new
        {
            @event = "alert." + ev.Kind.ToString().ToLowerInvariant(),
            ruleId = ev.RuleId, ruleName = ev.RuleName, severity = ev.Severity.ToString(),
            value = ev.Value, threshold = ev.Threshold, message = ev.Message,
            incidentId = ev.IncidentId, timestamp = DateTime.SpecifyKind(ev.Timestamp, DateTimeKind.Utc),
        };
    }
}
