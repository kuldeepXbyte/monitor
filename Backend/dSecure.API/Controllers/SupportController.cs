using System.ComponentModel.DataAnnotations;
using System.Net;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Email;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

public sealed record NewTicketRequest([Required, MaxLength(150)] string Subject, TicketCategory Category, [Required, MaxLength(4000)] string Body);
public sealed record ReplyRequest([Required, MaxLength(4000)] string Body, bool Close = false);
public sealed record TicketDto(Guid Id, string Subject, TicketCategory Category, TicketStatus Status, string CreatedBy, string? Organization, DateTime CreatedAt, DateTime UpdatedAt);
public sealed record TicketMessageDto(string Author, bool FromStaff, string Body, DateTime CreatedAt);
public sealed record TicketDetailDto(TicketDto Ticket, List<TicketMessageDto> Messages);

/// <summary>Support requests of the caller's organization. Stays reachable when the plan has ended or the organization is suspended.</summary>
[ApiController]
[Route("api/support/tickets")]
[Authorize]
public sealed class SupportController(AppDbContext db) : ControllerBase
{
    private const int MaxOpenPerOrg = 20;

    [HttpGet]
    public async Task<List<TicketDto>> List(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var rows = await db.SupportTickets.AsNoTracking().Where(t => t.OrganizationId == orgId).OrderByDescending(t => t.UpdatedAt).Take(100).ToListAsync(ct);
        return rows.Select(t => Tickets.ToDto(t, null)).ToList();
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<TicketDetailDto>> Get(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var t = await db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == orgId, ct);
        return t is null ? NotFound() : await Tickets.DetailAsync(db, t, null, ct);
    }

    /// <summary>Any member may ask for help, viewers included.</summary>
    [HttpPost]
    public async Task<ActionResult<TicketDetailDto>> Create(NewTicketRequest req, CancellationToken ct)
    {
        var (orgId, userId) = (User.OrgId(), User.UserId());
        if (!Enum.IsDefined(req.Category)) return BadRequest(new ProblemDetails { Status = 400, Title = "Unknown category." });
        if (await db.SupportTickets.CountAsync(t => t.OrganizationId == orgId && t.Status != TicketStatus.Closed, ct) >= MaxOpenPerOrg)
            return Conflict(new ProblemDetails { Status = 409, Title = "There are too many open requests. Reply to an existing one." });
        var email = await db.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstAsync(ct);
        var t = new SupportTicket { OrganizationId = orgId, CreatedByUserId = userId, CreatedByEmail = email, Subject = req.Subject.Trim(), Category = req.Category };
        db.SupportTickets.Add(t);
        db.TicketMessages.Add(new TicketMessage { TicketId = t.Id, OrganizationId = orgId, AuthorEmail = email, Body = req.Body.Trim() });
        await db.SaveChangesAsync(ct);
        return await Tickets.DetailAsync(db, t, null, ct);
    }

    [HttpPost("{id:guid}/reply")]
    public async Task<ActionResult<TicketDetailDto>> Reply(Guid id, ReplyRequest req, CancellationToken ct)
    {
        var (orgId, userId) = (User.OrgId(), User.UserId());
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == orgId, ct);
        if (t is null) return NotFound();
        var email = await db.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstAsync(ct);
        db.TicketMessages.Add(new TicketMessage { TicketId = t.Id, OrganizationId = orgId, AuthorEmail = email, Body = req.Body.Trim() });
        t.Status = req.Close ? TicketStatus.Closed : TicketStatus.Open;
        t.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return await Tickets.DetailAsync(db, t, null, ct);
    }
}

[ApiController]
[Route("api/admin/tickets")]
[Authorize(Policy = Policies.SuperAdmin)]
public sealed class AdminTicketsController(AppDbContext db, IEmailService email) : ControllerBase
{
    [HttpGet]
    public async Task<List<TicketDto>> List([FromQuery] TicketStatus? status, CancellationToken ct)
    {
        var q = db.SupportTickets.AsNoTracking();
        if (status is { } s) q = q.Where(t => t.Status == s);
        var rows = await q.OrderByDescending(t => t.UpdatedAt).Take(200)
            .Join(db.Organizations, t => t.OrganizationId, o => o.Id, (t, o) => new { t, o.Name }).ToListAsync(ct);
        return rows.OrderByDescending(x => x.t.UpdatedAt).Select(x => Tickets.ToDto(x.t, x.Name)).ToList();
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<TicketDetailDto>> Get(Guid id, CancellationToken ct)
    {
        var t = await db.SupportTickets.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        return await Tickets.DetailAsync(db, t, await db.Organizations.Where(o => o.Id == t.OrganizationId).Select(o => o.Name).FirstAsync(ct), ct);
    }

    [HttpPost("{id:guid}/reply")]
    public async Task<ActionResult<TicketDetailDto>> Reply(Guid id, ReplyRequest req, CancellationToken ct)
    {
        var t = await db.SupportTickets.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return NotFound();
        var userId = User.UserId();
        var me = await db.Users.Where(u => u.Id == userId).Select(u => u.Email).FirstAsync(ct);
        db.TicketMessages.Add(new TicketMessage { TicketId = t.Id, OrganizationId = t.OrganizationId, AuthorEmail = me, FromStaff = true, Body = req.Body.Trim() });
        t.Status = req.Close ? TicketStatus.Closed : TicketStatus.Answered;
        t.UpdatedAt = DateTime.UtcNow;
        email.Enqueue(new EmailRequest(t.CreatedByEmail, null, $"Reply to your support request: {t.Subject}",
            $"<p>{WebUtility.HtmlEncode(req.Body.Trim()).Replace("\n", "<br>")}</p><p>Answer in dSecure under Support.</p>",
            $"{req.Body.Trim()}\n\nAnswer in dSecure under Support.", DateTime.UtcNow.AddDays(3)));
        await db.SaveChangesAsync(ct);
        return await Tickets.DetailAsync(db, t, null, ct);
    }
}

internal static class Tickets
{
    public static TicketDto ToDto(SupportTicket t, string? organization) =>
        new(t.Id, t.Subject, t.Category, t.Status, t.CreatedByEmail, organization, Utc(t.CreatedAt), Utc(t.UpdatedAt));

    public static async Task<TicketDetailDto> DetailAsync(AppDbContext db, SupportTicket t, string? organization, CancellationToken ct)
    {
        var messages = await db.TicketMessages.AsNoTracking().Where(m => m.TicketId == t.Id).OrderBy(m => m.Id).ToListAsync(ct);
        return new(ToDto(t, organization), messages.Select(m => new TicketMessageDto(m.FromStaff ? "Support" : m.AuthorEmail, m.FromStaff, m.Body, Utc(m.CreatedAt))).ToList());
    }

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
}
