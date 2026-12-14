using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NexGuard.API.Security;
using NexGuard.Domain;

namespace NexGuard.API.Controllers;

public sealed record MetricSeriesDto(string Name, MetricAggregation Aggregation, int BucketSeconds, IReadOnlyList<SeriesPoint> Points);

[ApiController]
[Route("api/metrics")]
[Authorize]
public sealed class MetricsController(IMetricStore metrics) : ControllerBase
{
    [HttpGet("names")]
    public async Task<IReadOnlyList<MetricName>> Names([FromQuery] Guid? applicationId, CancellationToken ct) =>
        await metrics.ListNamesAsync(User.OrgId(), applicationId, ct);

    /// <summary>Time series for one metric. Omit bucketSeconds to auto-size buckets to about 300 points.</summary>
    [HttpGet("query")]
    public async Task<ActionResult<MetricSeriesDto>> Query(
        [FromQuery] string name, [FromQuery] Guid? applicationId, [FromQuery] DateTime? from, [FromQuery] DateTime? to,
        [FromQuery] MetricAggregation agg = MetricAggregation.Avg, [FromQuery] int? bucketSeconds = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name)) return BadRequest(new ProblemDetails { Status = 400, Title = "name is required." });
        var end = (to ?? DateTime.UtcNow).ToUtc();
        var start = (from ?? end.AddHours(-1)).ToUtc();
        if (start >= end) return BadRequest(new ProblemDetails { Status = 400, Title = "'from' must be before 'to'." });
        if (end - start > TimeSpan.FromDays(31)) return BadRequest(new ProblemDetails { Status = 400, Title = "Time range is limited to 31 days." });

        var bucket = bucketSeconds ?? Math.Max(10, (int)Math.Ceiling((end - start).TotalSeconds / 300 / 10) * 10);
        var points = await metrics.QueryAsync(new MetricQuery
        {
            OrganizationId = User.OrgId(),
            Name = name.Trim(),
            ApplicationId = applicationId,
            From = start,
            To = end,
            Aggregation = agg,
            BucketSeconds = bucket,
        }, ct);
        return new MetricSeriesDto(name.Trim(), agg, bucket, points);
    }
}
