using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using dSecure.API.Admin;
using dSecure.API.Email;
using dSecure.API.Security;
using dSecure.Domain;
using dSecure.Infrastructure;

namespace dSecure.API.Controllers;

public sealed record NewInvoiceRequest(
    [Required, MaxLength(300)] string Description, [Range(0.01, 100_000_000)] decimal Amount, [Range(0, 100)] decimal TaxPercent,
    [Required, RegularExpression("^[A-Za-z]{3}$")] string Currency, [Range(0, 365)] int DueDays = 14);
public sealed record InvoiceStatusRequest(InvoiceStatus Status);
public sealed record InvoiceDto(
    Guid Id, Guid OrganizationId, string? Organization, string Number, string Description, decimal Amount, decimal TaxPercent, decimal Total,
    string Currency, InvoiceStatus Status, DateTime IssuedAt, DateTime DueAt, DateTime? PaidAt);
public sealed record CurrencyRevenue(string Currency, decimal Paid30d, decimal PaidTotal, decimal Outstanding, int OverdueCount);
public sealed record RevenueDto(List<CurrencyRevenue> Currencies, int PaidOrganizations, int TrialOrganizations, List<InvoiceDto> Invoices);

[ApiController]
public sealed class InvoicesController(AppDbContext db, IPlatformAudit audit, IEmailService email) : ControllerBase
{
    /// <summary>The caller organization's invoices (also reachable when the plan has ended).</summary>
    [HttpGet("api/billing/invoices")]
    [Authorize(Policy = Policies.CanAdminister)]
    public async Task<List<InvoiceDto>> Mine(CancellationToken ct)
    {
        var orgId = User.OrgId();
        var name = await db.Organizations.Where(o => o.Id == orgId).Select(o => o.Name).FirstAsync(ct);
        return (await db.Invoices.AsNoTracking().Where(i => i.OrganizationId == orgId).OrderByDescending(i => i.IssuedAt).ToListAsync(ct))
            .Select(i => ToDto(i, name)).ToList();
    }

    [HttpGet("api/admin/invoices")]
    [Authorize(Policy = Policies.SuperAdmin)]
    public async Task<RevenueDto> Revenue(CancellationToken ct)
    {
        var rows = await db.Invoices.AsNoTracking().Join(db.Organizations, i => i.OrganizationId, o => o.Id, (i, o) => new { i, o.Name }).ToListAsync(ct);
        var now = DateTime.UtcNow;
        var currencies = rows.Select(r => r.i).GroupBy(i => i.Currency).Select(g => new CurrencyRevenue(g.Key,
            g.Where(i => i.Status == InvoiceStatus.Paid && i.PaidAt >= now.AddDays(-30)).Sum(i => i.Total),
            g.Where(i => i.Status == InvoiceStatus.Paid).Sum(i => i.Total),
            g.Where(i => i.Status == InvoiceStatus.Unpaid).Sum(i => i.Total),
            g.Count(i => i.Status == InvoiceStatus.Unpaid && i.DueAt < now))).ToList();
        var customers = db.Organizations.Where(o => !o.IsPlatform && (o.PlanEndsAt == null || o.PlanEndsAt > now));
        return new(currencies, await customers.CountAsync(o => o.Plan != PlanTier.Trial, ct), await customers.CountAsync(o => o.Plan == PlanTier.Trial, ct),
            rows.OrderByDescending(r => r.i.IssuedAt).Take(200).Select(r => ToDto(r.i, r.Name)).ToList());
    }

    [HttpPost("api/admin/organizations/{organizationId:guid}/invoices")]
    [Authorize(Policy = Policies.SuperAdmin)]
    public async Task<ActionResult<InvoiceDto>> Raise(Guid organizationId, NewInvoiceRequest req, CancellationToken ct)
    {
        var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == organizationId, ct);
        if (org is null) return NotFound();
        var now = DateTime.UtcNow;
        var invoice = new Invoice
        {
            OrganizationId = organizationId,
            Number = $"INV-{now:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
            Description = req.Description.Trim(), Amount = Math.Round(req.Amount, 2), TaxPercent = Math.Round(req.TaxPercent, 2),
            Currency = req.Currency.ToUpperInvariant(), DueAt = now.AddDays(req.DueDays),
        };
        db.Invoices.Add(invoice);
        audit.Record(PlatformActions.InvoiceRaised, "invoice", invoice.Id.ToString(), organizationId, $"{invoice.Number} {invoice.Total} {invoice.Currency}");
        var admins = await db.OrganizationMembers.Where(m => m.OrganizationId == organizationId && (m.Role == OrgRole.Owner || m.Role == OrgRole.Administrator))
            .Select(m => m.User!.Email).ToListAsync(ct);
        var text = $"Invoice {invoice.Number} for {invoice.Total} {invoice.Currency} is due on {invoice.DueAt:yyyy-MM-dd}. See Settings > Plan & billing.";
        foreach (var to in admins)
            email.Enqueue(new EmailRequest(to, null, $"New invoice {invoice.Number}", $"<p>{text}</p>", text, now.AddDays(3)));
        await db.SaveChangesAsync(ct);
        return ToDto(invoice, org.Name);
    }

    [HttpPut("api/admin/invoices/{id:guid}/status")]
    [Authorize(Policy = Policies.SuperAdmin)]
    public async Task<IActionResult> SetStatus(Guid id, InvoiceStatusRequest req, CancellationToken ct)
    {
        if (!Enum.IsDefined(req.Status)) return BadRequest(new ProblemDetails { Status = 400, Title = "Unknown status." });
        var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Id == id, ct);
        if (invoice is null) return NotFound();
        invoice.Status = req.Status;
        invoice.PaidAt = req.Status == InvoiceStatus.Paid ? DateTime.UtcNow : null;
        audit.Record(PlatformActions.InvoiceStatusChanged, "invoice", id.ToString(), invoice.OrganizationId, $"{invoice.Number}: {req.Status}");
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    private static InvoiceDto ToDto(Invoice i, string? org) => new(i.Id, i.OrganizationId, org, i.Number, i.Description, i.Amount, i.TaxPercent, i.Total,
        i.Currency, i.Status, Utc(i.IssuedAt), Utc(i.DueAt), i.PaidAt is { } p ? Utc(p) : null);
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
}
