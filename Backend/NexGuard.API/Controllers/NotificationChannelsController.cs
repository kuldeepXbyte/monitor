using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexGuard.API.Accounts;
using NexGuard.API.Alerting;
using NexGuard.API.Contracts;
using NexGuard.API.Security;
using NexGuard.Domain;
using NexGuard.Infrastructure;

namespace NexGuard.API.Controllers;

[ApiController]
[Route("api/notification-channels")]
[Authorize]
public sealed class NotificationChannelsController(AppDbContext db, WebhookSender sender, IAuditLog audit, IOptions<AlertOptions> options, ILogger<NotificationChannelsController> log) : ControllerBase
{
    private const int MaxChannelsPerOrg = 20;

    [HttpGet]
    public async Task<List<ChannelDto>> List(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var rows = await db.NotificationChannels.AsNoTracking().Where(c => c.OrganizationId == orgId).OrderBy(c => c.Name).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    [HttpPost]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<ChannelDto>> Create(CreateChannelRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var error = OutboundPolicy.ValidateUrl(req.Url, options.Value.AllowPrivateWebhookTargets, out var uri);
        if (error is not null) return BadRequest(new ProblemDetails { Status = 400, Title = error });
        if (await db.NotificationChannels.CountAsync(c => c.OrganizationId == orgId, ct) >= MaxChannelsPerOrg)
            return Conflict(new ProblemDetails { Status = 409, Title = $"At most {MaxChannelsPerOrg} channels per organization." });

        var channel = new NotificationChannel
        {
            OrganizationId = orgId,
            Name = req.Name.Trim(),
            Type = req.Type,
            ProtectedUrl = sender.Protect(uri!.ToString()),
            UrlHint = uri.Host,
            CreatedByUserId = User.UserId(),
        };
        db.NotificationChannels.Add(channel);
        audit.Record(orgId, AuditActions.ChannelCreated, "channel", channel.Id.ToString(), $"{channel.Name} ({channel.Type}, {channel.UrlHint})");
        await db.SaveChangesAsync(ct);
        log.LogInformation("Notification channel {ChannelId} created in organization {OrganizationId}", channel.Id, orgId);
        return CreatedAtAction(nameof(List), ToDto(channel));
    }

    /// <summary>Sends a test message to the channel and reports whether the destination accepted it.</summary>
    [HttpPost("{id:guid}/test")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<ChannelTestResult>> Test(Guid id, CancellationToken ct)
    {
        var channel = await db.NotificationChannels.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.OrganizationId == User.OrgId(), ct);
        if (channel is null) return NotFound();
        try { await sender.SendTestAsync(channel, ct); return new ChannelTestResult(true, null); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            // The destination is unreachable/blocked/rejected the call: that is the answer to the test, not a server fault.
            return new ChannelTestResult(false, ex is TaskCanceledException ? "Timed out." : ex.Message);
        }
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var channel = await db.NotificationChannels.FirstOrDefaultAsync(c => c.Id == id && c.OrganizationId == orgId, ct);
        if (channel is null) return NotFound();

        foreach (var rule in await db.AlertRules.Where(r => r.OrganizationId == orgId).ToListAsync(ct))
            if (rule.ChannelIds.Contains(id)) rule.ChannelIds = rule.ChannelIds.Where(x => x != id).ToList();
        db.NotificationChannels.Remove(channel);
        audit.Record(orgId, AuditActions.ChannelDeleted, "channel", id.ToString(), channel.Name);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static ChannelDto ToDto(NotificationChannel c) => new(c.Id, c.Name, c.Type, c.UrlHint, c.CreatedAt);
}
