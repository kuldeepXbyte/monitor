using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Alerting;
using dSecure.API.Reports;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

public sealed record ScheduleRequest(ReportType Type, ReportFrequency Frequency, [Required, MaxLength(1000)] string Recipients);
public sealed record ScheduleDto(Guid Id, ReportType Type, ReportFrequency Frequency, string Recipients, DateTime NextRunAt, DateTime? LastRunAt);

[ApiController]
[Route("api/reports")]
[Authorize]
public sealed class ReportsController(AppDbContext db, ReportBuilder reports) : ControllerBase
{
    private const int MaxSchedules = 20;

    [HttpGet("{type}")]
    public async Task<ActionResult<Report>> Get(ReportType type, [FromQuery] int days = 7, CancellationToken ct = default)
    {
        if (!Enum.IsDefined(type)) return NotFound();
        var to = DateTime.UtcNow;
        return await reports.BuildAsync(User.OrgId(), type, to.AddDays(-Math.Clamp(days, 1, 31)), to, ct);
    }

    [HttpGet("schedules")]
    public async Task<List<ScheduleDto>> Schedules(CancellationToken ct)
    {
        var orgId = User.OrgId();
        return (await db.ReportSchedules.AsNoTracking().Where(s => s.OrganizationId == orgId).OrderBy(s => s.CreatedAt).ToListAsync(ct)).Select(ToDto).ToList();
    }

    [HttpPost("schedules")]
    [Authorize(Policy = Policies.CanAdminister)]
    public async Task<ActionResult<ScheduleDto>> Add(ScheduleRequest req, CancellationToken ct)
    {
        var orgId = User.OrgId();
        if (!Enum.IsDefined(req.Type) || !Enum.IsDefined(req.Frequency)) return Bad("Unknown report or frequency.");
        var addresses = EmailChannel.Parse(req.Recipients);
        if (addresses.Count is 0 or > EmailChannel.MaxRecipients || (await EmailChannel.MembersAmongAsync(db, orgId, addresses, ct)).Count != addresses.Count)
            return Bad($"Enter 1 to {EmailChannel.MaxRecipients} email addresses of members of your organization.");
        if (await db.ReportSchedules.CountAsync(s => s.OrganizationId == orgId, ct) >= MaxSchedules)
            return Conflict(new ProblemDetails { Status = 409, Title = $"At most {MaxSchedules} schedules per organization." });
        var schedule = new ReportSchedule
        {
            OrganizationId = orgId, Type = req.Type, Frequency = req.Frequency, Recipients = string.Join(",", addresses),
            NextRunAt = ReportProcessor.Next(req.Frequency, DateTime.UtcNow),
        };
        db.ReportSchedules.Add(schedule);
        await db.SaveChangesAsync(ct);
        return ToDto(schedule);
    }

    [HttpDelete("schedules/{id:guid}")]
    [Authorize(Policy = Policies.CanAdminister)]
    public async Task<IActionResult> Remove(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var removed = await db.ReportSchedules.Where(s => s.Id == id && s.OrganizationId == orgId).ExecuteDeleteAsync(ct);
        return removed == 0 ? NotFound() : NoContent();
    }

    private ActionResult Bad(string message) => BadRequest(new ProblemDetails { Status = 400, Title = message });
    private static ScheduleDto ToDto(ReportSchedule s) => new(s.Id, s.Type, s.Frequency, s.Recipients,
        DateTime.SpecifyKind(s.NextRunAt, DateTimeKind.Utc), s.LastRunAt is { } l ? DateTime.SpecifyKind(l, DateTimeKind.Utc) : null);
}
