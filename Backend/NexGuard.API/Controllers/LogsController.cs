using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexGuard.API.Contracts;
using NexGuard.API.Security;
using NexGuard.Domain;

namespace NexGuard.API.Controllers;

[ApiController]
[Route("api/logs")]
[Authorize]
public sealed class LogsController(ILogStore logs) : ControllerBase
{
    /// <param name="levels">Comma-separated, e.g. "Error,Critical".</param>
    [HttpGet]
    public async Task<ActionResult<PagedResult<LogDto>>> Search(
        [FromQuery] Guid? applicationId, [FromQuery] string? levels, [FromQuery] string? search, [FromQuery] string? host,
        [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        List<LogSeverity>? levelList = null;
        if (!string.IsNullOrWhiteSpace(levels))
        {
            levelList = [];
            foreach (var part in levels.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Enum.TryParse<LogSeverity>(part, ignoreCase: true, out var lvl))
                    return BadRequest(new ProblemDetails { Status = 400, Title = $"Unknown log level '{part}'." });
                levelList.Add(lvl);
            }
        }

        var result = await logs.SearchAsync(new LogQuery
        {
            OrganizationId = User.OrgId(), // from the token only
            ApplicationId = applicationId,
            Levels = levelList,
            Search = search is { Length: > 200 } ? search[..200] : search,
            Host = host,
            From = from?.ToUtc(),
            To = to?.ToUtc(),
            Page = page,
            PageSize = pageSize,
        }, ct);

        return new PagedResult<LogDto>(result.Items.Select(ToDto).ToList(), result.Page, result.PageSize, result.Total);
    }

    private static LogDto ToDto(LogEntry l) => new(
        l.Id, l.ApplicationId, DateTime.SpecifyKind(l.Timestamp, DateTimeKind.Utc), l.Level, l.Message, l.Service, l.Host, l.Environment,
        l.Exception, l.TraceId, l.SpanId,
        l.PropertiesJson is null ? null : JsonSerializer.Deserialize<JsonElement>(l.PropertiesJson));
}
