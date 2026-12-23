using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Accounts;
using dSecure.API.Security;
using dSecure.API.Vulnerabilities;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

public sealed record ManifestUpload(Guid? ApplicationId, [Required, MaxLength(200)] string FileName, [Required, MaxLength(2_000_000)] string Content);
public sealed record ManifestDto(Guid Id, Guid ApplicationId, string FileName, int PackageCount, DateTime UploadedAt, DateTime? ScannedAt, string? ScanError, int OpenFindings);
public sealed record FindingDto(
    Guid Id, FindingSource Source, Guid SourceId, string SourceName, string Title, SecuritySeverity Severity, string Detail, string Remediation,
    FindingStatus Status, DateTime FirstSeenAt, DateTime LastSeenAt, DateTime? ResolvedAt);
public sealed record FindingPage(List<FindingDto> Items, int Total, int Page);
public sealed record FindingSeverityCount(SecuritySeverity Severity, int Count);
public sealed record VulnerabilityOverview(int Open, int Ignored, int Resolved30d, List<FindingSeverityCount> OpenBySeverity);
public sealed record FindingStatusRequest(FindingStatus Status);

[ApiController]
[Authorize]
public sealed class VulnerabilitiesController(AppDbContext db, DependencyScanner scanner, IAuditLog audit) : ControllerBase
{
    private const int MaxManifestsPerOrg = 100, PageSize = 50;

    [HttpGet("api/vulnerabilities/overview")]
    public async Task<VulnerabilityOverview> Overview(CancellationToken ct)
    {
        var mine = db.VulnerabilityFindings.Where(f => f.OrganizationId == User.OrgId());
        var open = await mine.Where(f => f.Status == FindingStatus.Open).GroupBy(f => f.Severity).Select(g => new FindingSeverityCount(g.Key, g.Count())).ToListAsync(ct);
        var since = DateTime.UtcNow.AddDays(-30);
        return new(open.Sum(s => s.Count), await mine.CountAsync(f => f.Status == FindingStatus.Ignored, ct),
            await mine.CountAsync(f => f.Status == FindingStatus.Resolved && f.ResolvedAt >= since, ct), open);
    }

    [HttpGet("api/vulnerabilities/findings")]
    public async Task<FindingPage> Findings([FromQuery] FindingStatus? status, [FromQuery] FindingSource? source, [FromQuery] SecuritySeverity? severity, [FromQuery] int page = 1, CancellationToken ct = default)
    {
        var orgId = User.OrgId();
        var q = db.VulnerabilityFindings.AsNoTracking().Where(f => f.OrganizationId == orgId);
        if (status is { } st) q = q.Where(f => f.Status == st);
        if (source is { } so) q = q.Where(f => f.Source == so);
        if (severity is { } se) q = q.Where(f => f.Severity == se);
        page = Math.Max(1, page);
        var total = await q.CountAsync(ct);
        // Severity is stored as text, so it is ranked explicitly.
        var rows = await q.OrderByDescending(f => f.Severity == SecuritySeverity.Critical ? 4 : f.Severity == SecuritySeverity.High ? 3 : f.Severity == SecuritySeverity.Medium ? 2 : 1)
            .ThenByDescending(f => f.FirstSeenAt).Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(ct);
        return new(rows.Select(f => new FindingDto(f.Id, f.Source, f.SourceId, f.SourceName, f.Title, f.Severity, f.Detail, f.Remediation, f.Status,
            Utc(f.FirstSeenAt), Utc(f.LastSeenAt), f.ResolvedAt is { } r ? Utc(r) : null)).ToList(), total, page);
    }

    [HttpPost("api/vulnerabilities/findings/{id:guid}/status")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> SetStatus(Guid id, FindingStatusRequest req, CancellationToken ct)
    {
        if (req.Status is not (FindingStatus.Open or FindingStatus.Ignored)) return Bad("A finding can be ignored or reopened. It resolves by itself once the problem is gone.");
        var orgId = User.OrgId();
        var finding = await db.VulnerabilityFindings.FirstOrDefaultAsync(f => f.Id == id && f.OrganizationId == orgId, ct);
        if (finding is null) return NotFound();
        finding.Status = req.Status;
        finding.ResolvedAt = null;
        audit.Record(orgId, AuditActions.FindingStatusChanged, "finding", id.ToString(), $"{req.Status}: {finding.Title}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpGet("api/vulnerabilities/manifests")]
    public async Task<List<ManifestDto>> Manifests(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var rows = await db.DependencyManifests.AsNoTracking().Where(m => m.OrganizationId == orgId).OrderBy(m => m.FileName).ToListAsync(ct);
        var open = await db.VulnerabilityFindings.Where(f => f.OrganizationId == orgId && f.Source == FindingSource.Dependency && f.Status == FindingStatus.Open)
            .GroupBy(f => f.SourceId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return rows.Select(m => ToDto(m, open.GetValueOrDefault(m.Id))).ToList();
    }

    [HttpPost("api/vulnerabilities/manifests")]
    [Authorize(Policy = Policies.CanWrite)]
    [RequestSizeLimit(2_500_000)]
    public Task<ActionResult<ManifestDto>> Upload(ManifestUpload req, CancellationToken ct) =>
        req.ApplicationId is { } appId ? StoreAsync(User.OrgId(), appId, req, ct) : Task.FromResult<ActionResult<ManifestDto>>(Bad("Choose an application."));

    /// <summary>The same from a build pipeline, with the application's API key.</summary>
    [HttpPost("api/ingest/dependencies")]
    [Authorize(AuthenticationSchemes = ApiKeys.Scheme)]
    [EnableRateLimiting("ingest")]
    [RequestSizeLimit(2_500_000)]
    public Task<ActionResult<ManifestDto>> Ingest(ManifestUpload req, CancellationToken ct) => StoreAsync(User.OrgId(), User.AppId(), req, ct);

    private async Task<ActionResult<ManifestDto>> StoreAsync(Guid orgId, Guid appId, ManifestUpload req, CancellationToken ct)
    {
        if (!await db.Applications.AnyAsync(a => a.Id == appId && a.OrganizationId == orgId, ct)) return NotFound();
        var fileName = Path.GetFileName(req.FileName.Trim());
        var packages = ManifestParser.Parse(fileName, req.Content);
        if (packages is null) return Bad($"Unsupported or unreadable file. Send {ManifestParser.Supported}.");
        if (packages.Count == 0) return Bad("No packages with exact versions were found in the file.");

        var manifest = await db.DependencyManifests.FirstOrDefaultAsync(m => m.OrganizationId == orgId && m.ApplicationId == appId && m.FileName == fileName, ct);
        if (manifest is null)
        {
            if (await db.DependencyManifests.CountAsync(m => m.OrganizationId == orgId, ct) >= MaxManifestsPerOrg)
                return Conflict(new ProblemDetails { Status = 409, Title = $"At most {MaxManifestsPerOrg} dependency files per organization." });
            manifest = new DependencyManifest { OrganizationId = orgId, ApplicationId = appId, FileName = fileName };
            db.DependencyManifests.Add(manifest);
        }
        manifest.PackagesJson = JsonSerializer.Serialize(packages);
        manifest.PackageCount = packages.Count;
        manifest.UploadedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await scanner.ScanAsync(manifest, ct);
        return ToDto(manifest, await db.VulnerabilityFindings.CountAsync(f => f.SourceId == manifest.Id && f.Status == FindingStatus.Open, ct));
    }

    [HttpDelete("api/vulnerabilities/manifests/{id:guid}")]
    [Authorize(Policy = Policies.CanWrite)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var orgId = User.OrgId();
        var manifest = await db.DependencyManifests.FirstOrDefaultAsync(m => m.Id == id && m.OrganizationId == orgId, ct);
        if (manifest is null) return NotFound();
        await db.VulnerabilityFindings.Where(f => f.OrganizationId == orgId && f.SourceId == id).ExecuteDeleteAsync(ct);
        db.DependencyManifests.Remove(manifest);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private ActionResult Bad(string message) => BadRequest(new ProblemDetails { Status = 400, Title = message });
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static ManifestDto ToDto(DependencyManifest m, int open) =>
        new(m.Id, m.ApplicationId, m.FileName, m.PackageCount, Utc(m.UploadedAt), m.ScannedAt is { } s ? Utc(s) : null, m.ScanError, open);
}
