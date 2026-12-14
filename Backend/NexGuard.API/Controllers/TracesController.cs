using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexGuard.API.Security;
using NexGuard.Domain;

namespace NexGuard.API.Controllers;

public sealed record SpanDto(
    string SpanId, string? ParentSpanId, string Name, string? Service, int Kind, DateTime StartTime, double DurationMs,
    int StatusCode, string? StatusMessage, JsonElement? Attributes, JsonElement? Events);

public sealed record TraceDetailDto(string TraceId, Guid ApplicationId, IReadOnlyList<SpanDto> Spans);

[ApiController]
[Route("api/traces")]
[Authorize]
public sealed partial class TracesController(ITraceStore traces) : ControllerBase
{
    [GeneratedRegex("^[0-9a-fA-F]{1,32}$")]
    private static partial Regex HexId();

    [HttpGet]
    public async Task<ActionResult<PagedResult<TraceSummary>>> Search(
        [FromQuery] Guid? applicationId, [FromQuery] string? service, [FromQuery] string? traceId,
        [FromQuery] bool errorsOnly, [FromQuery] double? minDurationMs, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(traceId) && !HexId().IsMatch(traceId.Trim()))
            return BadRequest(new ProblemDetails { Status = 400, Title = "traceId must be hexadecimal." });

        return await traces.SearchAsync(new TraceQuery
        {
            OrganizationId = User.OrgId(),
            ApplicationId = applicationId,
            Service = service,
            TraceId = traceId,
            ErrorsOnly = errorsOnly,
            MinDurationMs = minDurationMs,
            From = from?.ToUtc(),
            To = to?.ToUtc(),
            Page = page,
            PageSize = pageSize,
        }, ct);
    }

    [HttpGet("{traceId}")]
    public async Task<ActionResult<TraceDetailDto>> Get(string traceId, CancellationToken ct)
    {
        if (!HexId().IsMatch(traceId)) return NotFound();
        var spans = await traces.GetTraceAsync(User.OrgId(), traceId, ct);
        if (spans.Count == 0) return NotFound();

        static JsonElement? J(string? json) => json is null ? null : JsonSerializer.Deserialize<JsonElement>(json);
        return new TraceDetailDto(spans[0].TraceId, spans[0].ApplicationId, spans.Select(s => new SpanDto(
            s.SpanId, s.ParentSpanId, s.Name, s.Service, s.Kind, DateTime.SpecifyKind(s.StartTime, DateTimeKind.Utc), s.DurationMs,
            s.StatusCode, s.StatusMessage, J(s.AttributesJson), J(s.EventsJson))).ToList());
    }
}
