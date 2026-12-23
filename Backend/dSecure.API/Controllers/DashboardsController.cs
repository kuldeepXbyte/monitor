using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

public sealed record Widget(
    [Required, MaxLength(30)] string Type, [Required, MaxLength(100)] string Title,
    [MaxLength(300)] string? Metric, [MaxLength(10)] string? Aggregation, Guid? ApplicationId, [MaxLength(200)] string? Service, bool Wide);
public sealed record DashboardRequest([Required, MaxLength(100)] string Name, bool Shared, [Required, MaxLength(20)] List<Widget> Widgets);
public sealed record DashboardDto(Guid Id, string Name, bool Shared, bool Mine, List<Widget> Widgets, DateTime UpdatedAt);

[ApiController]
[Route("api/dashboards")]
[Authorize]
public sealed class DashboardsController(AppDbContext db) : ControllerBase
{
    private const int MaxPerOrg = 100;
    private static readonly string[] Types = ["metric", "logs", "requests", "errors", "latency", "hosts", "security", "monitors", "vulnerabilities", "incidents"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private IQueryable<Dashboard> Visible()
    {
        var (org, user) = (User.OrgId(), User.UserId());
        return db.Dashboards.Where(d => d.OrganizationId == org && (d.Shared || d.OwnerUserId == user));
    }

    [HttpGet]
    public async Task<List<DashboardDto>> List(CancellationToken ct) =>
        (await Visible().AsNoTracking().OrderBy(d => d.Name).ToListAsync(ct)).Select(ToDto).ToList();

    [HttpPost]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<DashboardDto>> Create(DashboardRequest req, CancellationToken ct)
    {
        if (Invalid(req) is { } error) return BadRequest(new ProblemDetails { Status = 400, Title = error });
        var orgId = User.OrgId();
        if (await db.Dashboards.CountAsync(d => d.OrganizationId == orgId, ct) >= MaxPerOrg)
            return Conflict(new ProblemDetails { Status = 409, Title = $"At most {MaxPerOrg} dashboards per organization." });
        var d = new Dashboard { OrganizationId = orgId, OwnerUserId = User.UserId() };
        Apply(d, req);
        db.Dashboards.Add(d);
        await db.SaveChangesAsync(ct);
        return ToDto(d);
    }

    /// <summary>Anyone who can write may edit a shared dashboard; a private one is its owner's only.</summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<ActionResult<DashboardDto>> Update(Guid id, DashboardRequest req, CancellationToken ct)
    {
        var d = await Visible().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        if (Invalid(req) is { } error) return BadRequest(new ProblemDetails { Status = 400, Title = error });
        Apply(d, req with { Shared = d.OwnerUserId == User.UserId() ? req.Shared : d.Shared });
        await db.SaveChangesAsync(ct);
        return ToDto(d);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var d = await Visible().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (d is null) return NotFound();
        db.Dashboards.Remove(d);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static string? Invalid(DashboardRequest r) =>
        r.Widgets.Any(w => !Types.Contains(w.Type)) ? "Unknown widget type."
        : r.Widgets.Any(w => w.Type == "metric" && string.IsNullOrWhiteSpace(w.Metric)) ? "Choose a metric for every metric widget." : null;

    private static void Apply(Dashboard d, DashboardRequest r)
    {
        d.Name = r.Name.Trim();
        d.Shared = r.Shared;
        d.WidgetsJson = JsonSerializer.Serialize(r.Widgets, Json);
        d.UpdatedAt = DateTime.UtcNow;
    }

    private DashboardDto ToDto(Dashboard d) => new(d.Id, d.Name, d.Shared, d.OwnerUserId == User.UserId(),
        JsonSerializer.Deserialize<List<Widget>>(d.WidgetsJson, Json) ?? [], DateTime.SpecifyKind(d.UpdatedAt, DateTimeKind.Utc));
}
