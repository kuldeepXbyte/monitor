using System.Net;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Email;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Alerting;

/// <summary>
/// Email notification channels. Recipients must be members of the organization, checked both when the channel is saved
/// and at every send, so the server cannot be used to mail strangers and former members stop receiving alerts.
/// </summary>
public static class EmailChannel
{
    public const int MaxRecipients = 10;

    public static List<string> Parse(string addresses) =>
        addresses.Split([',', ';', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(a => a.ToLowerInvariant()).Distinct().ToList();

    public static Task<List<string>> MembersAmongAsync(AppDbContext db, Guid organizationId, IReadOnlyList<string> addresses, CancellationToken ct) =>
        db.OrganizationMembers.Where(m => m.OrganizationId == organizationId && addresses.Contains(m.User!.Email.ToLower()))
            .Select(m => m.User!.Email).ToListAsync(ct);

    /// <summary>Adds one message per current recipient to the outbox and returns how many.</summary>
    public static async Task<int> EnqueueAsync(AppDbContext db, IEmailService email, WebhookSender secrets, NotificationChannel channel, string subject, string message, CancellationToken ct)
    {
        var recipients = await MembersAmongAsync(db, channel.OrganizationId, Parse(secrets.Unprotect(channel.ProtectedUrl)), ct);
        foreach (var to in recipients)
            email.Enqueue(new EmailRequest(to, null, subject, $"<p>{WebUtility.HtmlEncode(message)}</p>", message, DateTime.UtcNow.AddDays(1)));
        return recipients.Count;
    }
}
