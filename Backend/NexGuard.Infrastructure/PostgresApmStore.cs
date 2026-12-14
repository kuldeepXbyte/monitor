using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using NexGuard.Domain;

namespace NexGuard.Infrastructure;

/// <summary>
/// APM read model computed on the fly from <c>spans</c> (and <c>logs</c> for exceptions). No new tables.
/// Every query starts from one CTE, <c>f</c>, which applies the tenant scope (organization) first, then time,
/// application and service. SQL text is built only from closed enums and constants; every value is a parameter.
/// Never put a brace in these strings: EF formats raw SQL with <c>string.Format</c> when parameters are passed.
/// Attribute names cover both the older and the current OpenTelemetry semantic conventions.
/// </summary>
public sealed class PostgresApmStore(AppDbContext db) : IApmStore
{
    private const int QueryTimeoutSeconds = 20;

    /// <summary>An entry span is where a request enters a service: server/consumer kind, or any root span.</summary>
    private const string Entry = "(f.\"Kind\" IN (2,5) OR f.\"ParentSpanId\" IS NULL)";
    private const string DbSystem = "coalesce(f.a->>'db.system.name', f.a->>'db.system')";
    /// <summary>True when no span in the trace names this one as parent, i.e. the callee is not instrumented.</summary>
    private const string NoChild =
        "NOT EXISTS (SELECT 1 FROM spans c WHERE c.\"OrganizationId\" = @org AND c.\"TraceId\" = f.\"TraceId\" AND c.\"ParentSpanId\" = f.\"SpanId\")";

    private const string Base = """
        WITH f AS (
            SELECT s.*, coalesce(s."Service", '(unnamed)') AS svc, s."AttributesJson" AS a,
                   CASE WHEN jsonb_typeof(s."EventsJson") = 'array' THEN s."EventsJson" ELSE '[]'::jsonb END AS ev
            FROM spans s
            WHERE s."OrganizationId" = @org AND s."StartTime" >= @from AND s."StartTime" <= @to
              AND (@app::uuid IS NULL OR s."ApplicationId" = @app::uuid)
              AND (@svc::text IS NULL OR coalesce(s."Service", '(unnamed)') = @svc::text)
        )
        """;

    // ------------------------------------------------------------------ rows (column aliases = property names)
    private sealed class ServiceRow
    {
        public string Service { get; set; } = "";
        public Guid ApplicationId { get; set; }
        public long Requests { get; set; }
        public long Errors { get; set; }
        public double AvgMs { get; set; }
        public double P50Ms { get; set; }
        public double P95Ms { get; set; }
        public double P99Ms { get; set; }
        public long Spans { get; set; }
        public DateTime LastSeen { get; set; }
    }

    private sealed class SeriesRow
    {
        public DateTime Time { get; set; }
        public long Requests { get; set; }
        public long Errors { get; set; }
        public double AvgMs { get; set; }
        public double P95Ms { get; set; }
    }

    private sealed class EndpointRow
    {
        public string Service { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Method { get; set; }
        public long Calls { get; set; }
        public long Errors { get; set; }
        public double AvgMs { get; set; }
        public double P50Ms { get; set; }
        public double P95Ms { get; set; }
        public double P99Ms { get; set; }
        public double MaxMs { get; set; }
        public double TotalMs { get; set; }
    }

    private sealed class SlowRow
    {
        public string TraceId { get; set; } = "";
        public string SpanId { get; set; } = "";
        public string Service { get; set; } = "";
        public string Name { get; set; } = "";
        public DateTime StartTime { get; set; }
        public double DurationMs { get; set; }
        public double TypicalMs { get; set; }
        public bool HasError { get; set; }
    }

    private sealed class ErrorRow
    {
        public string Fingerprint { get; set; } = "";
        public string Service { get; set; } = "";
        public string? ExceptionType { get; set; }
        public string Message { get; set; } = "";
        public long Occurrences { get; set; }
        public long Traces { get; set; }
        public DateTime FirstSeen { get; set; }
        public DateTime LastSeen { get; set; }
        public string? SampleTraceId { get; set; }
        public string? SampleStackTrace { get; set; }
        public string Source { get; set; } = "";
    }

    private sealed class DatabaseRow
    {
        public string System { get; set; } = "";
        public string? Database { get; set; }
        public string Statement { get; set; } = "";
        public long Calls { get; set; }
        public long Errors { get; set; }
        public double AvgMs { get; set; }
        public double P95Ms { get; set; }
        public double MaxMs { get; set; }
        public double TotalMs { get; set; }
        public long Services { get; set; }
    }

    private sealed class ExternalRow
    {
        public string Host { get; set; } = "";
        public long Calls { get; set; }
        public long Errors { get; set; }
        public double AvgMs { get; set; }
        public double P95Ms { get; set; }
        public double MaxMs { get; set; }
        public double TotalMs { get; set; }
        public long Callers { get; set; }
        public DateTime LastSeen { get; set; }
    }

    private sealed class CodeRow
    {
        public string Service { get; set; } = "";
        public string Name { get; set; } = "";
        public string? Location { get; set; }
        public long Calls { get; set; }
        public long Errors { get; set; }
        public double AvgSelfMs { get; set; }
        public double P95Ms { get; set; }
        public double MaxMs { get; set; }
        public double TotalSelfMs { get; set; }
    }

    private sealed class EdgeRow
    {
        public string Source { get; set; } = "";
        public string Target { get; set; } = "";
        public long Calls { get; set; }
        public long Errors { get; set; }
        public double AvgMs { get; set; }
    }

    // ------------------------------------------------------------------ plumbing
    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);

    private static string Column(ApmSort sort) => sort switch
    {
        ApmSort.Calls => "\"Calls\"",
        ApmSort.AvgLatency => "\"AvgMs\"",
        ApmSort.P95 => "\"P95Ms\"",
        ApmSort.Errors => "\"Errors\"",
        _ => "\"TotalMs\"",
    };

    private async Task<List<T>> RunAsync<T>(string sql, ApmQuery q, CancellationToken ct, params NpgsqlParameter[] extra)
    {
        var ps = new List<NpgsqlParameter>
        {
            new("org", q.OrganizationId),
            new("from", Utc(q.From)),
            new("to", Utc(q.To)),
            new("app", NpgsqlDbType.Uuid) { Value = (object?)q.ApplicationId ?? DBNull.Value },
            new("svc", NpgsqlDbType.Text) { Value = string.IsNullOrWhiteSpace(q.Service) ? DBNull.Value : q.Service.Trim() },
            new("lim", Math.Clamp(q.Limit, 1, 200)),
        };
        ps.AddRange(extra);
        db.Database.SetCommandTimeout(QueryTimeoutSeconds);
        return await db.Database.SqlQueryRaw<T>(sql, ps.Cast<object>().ToArray()).ToListAsync(ct);
    }

    // ------------------------------------------------------------------ services
    public async Task<IReadOnlyList<ServiceStats>> ServicesAsync(ApmQuery q, CancellationToken ct)
    {
        var sql = $$"""
            {{Base}}
            SELECT f.svc AS "Service",
                   (array_agg(f."ApplicationId"))[1] AS "ApplicationId",
                   count(*) FILTER (WHERE {{Entry}}) AS "Requests",
                   count(*) FILTER (WHERE {{Entry}} AND f."StatusCode" = 2) AS "Errors",
                   coalesce(avg(f."DurationMs") FILTER (WHERE {{Entry}}), 0) AS "AvgMs",
                   coalesce(percentile_cont(0.5) WITHIN GROUP (ORDER BY f."DurationMs") FILTER (WHERE {{Entry}}), 0) AS "P50Ms",
                   coalesce(percentile_cont(0.95) WITHIN GROUP (ORDER BY f."DurationMs") FILTER (WHERE {{Entry}}), 0) AS "P95Ms",
                   coalesce(percentile_cont(0.99) WITHIN GROUP (ORDER BY f."DurationMs") FILTER (WHERE {{Entry}}), 0) AS "P99Ms",
                   count(*) AS "Spans",
                   max(f."StartTime") AS "LastSeen"
            FROM f
            GROUP BY f.svc
            ORDER BY "Requests" DESC, f.svc
            LIMIT @lim
            """;
        var rows = await RunAsync<ServiceRow>(sql, q, ct);
        return rows.Select(r => new ServiceStats(r.Service, r.ApplicationId, r.Requests, r.Errors, r.AvgMs, r.P50Ms, r.P95Ms, r.P99Ms,
            r.Spans, Utc(r.LastSeen))).ToList();
    }

    public async Task<IReadOnlyList<ServicePoint>> ServiceSeriesAsync(ApmQuery q, int bucketSeconds, CancellationToken ct)
    {
        var sql = $$"""
            {{Base}}
            SELECT to_timestamp(floor(extract(epoch from f."StartTime") / @bucket) * @bucket) AS "Time",
                   count(*) AS "Requests",
                   count(*) FILTER (WHERE f."StatusCode" = 2) AS "Errors",
                   avg(f."DurationMs") AS "AvgMs",
                   percentile_cont(0.95) WITHIN GROUP (ORDER BY f."DurationMs") AS "P95Ms"
            FROM f
            WHERE {{Entry}}
            GROUP BY 1
            ORDER BY 1
            LIMIT 5000
            """;
        var rows = await RunAsync<SeriesRow>(sql, q, ct, new NpgsqlParameter("bucket", (double)Math.Clamp(bucketSeconds, 1, 86_400)));
        return rows.Select(r => new ServicePoint(Utc(r.Time), r.Requests, r.Errors, r.AvgMs, r.P95Ms)).ToList();
    }

    // ------------------------------------------------------------------ requests
    public async Task<IReadOnlyList<EndpointStats>> EndpointsAsync(ApmQuery q, ApmSort sort, CancellationToken ct)
    {
        var sql = $$"""
            {{Base}}
            SELECT f.svc AS "Service", f."Name" AS "Name",
                   max(coalesce(f.a->>'http.request.method', f.a->>'http.method')) AS "Method",
                   count(*) AS "Calls",
                   count(*) FILTER (WHERE f."StatusCode" = 2) AS "Errors",
                   avg(f."DurationMs") AS "AvgMs",
                   percentile_cont(0.5) WITHIN GROUP (ORDER BY f."DurationMs") AS "P50Ms",
                   percentile_cont(0.95) WITHIN GROUP (ORDER BY f."DurationMs") AS "P95Ms",
                   percentile_cont(0.99) WITHIN GROUP (ORDER BY f."DurationMs") AS "P99Ms",
                   max(f."DurationMs") AS "MaxMs",
                   sum(f."DurationMs") AS "TotalMs"
            FROM f
            WHERE {{Entry}}
            GROUP BY f.svc, f."Name"
            ORDER BY {{Column(sort)}} DESC, f."Name"
            LIMIT @lim
            """;
        var rows = await RunAsync<EndpointRow>(sql, q, ct);
        return rows.Select(r => new EndpointStats(r.Service, r.Name, r.Method, r.Calls, r.Errors, r.AvgMs, r.P50Ms, r.P95Ms, r.P99Ms,
            r.MaxMs, r.TotalMs)).ToList();
    }

    public async Task<IReadOnlyList<SlowTransaction>> SlowTransactionsAsync(ApmQuery q, double minDurationMs, CancellationToken ct)
    {
        // "Typical" is the median of the same operation in the window, so a slow outlier is visible even on a slow endpoint.
        var sql = $$"""
            {{Base}}, typical AS (
                SELECT f.svc, f."Name", percentile_cont(0.5) WITHIN GROUP (ORDER BY f."DurationMs") AS med
                FROM f WHERE {{Entry}} GROUP BY f.svc, f."Name"
            )
            SELECT f."TraceId" AS "TraceId", f."SpanId" AS "SpanId", f.svc AS "Service", f."Name" AS "Name",
                   f."StartTime" AS "StartTime", f."DurationMs" AS "DurationMs",
                   coalesce(t.med, 0) AS "TypicalMs", (f."StatusCode" = 2) AS "HasError"
            FROM f
            JOIN typical t ON t.svc = f.svc AND t."Name" = f."Name"
            WHERE {{Entry}} AND f."DurationMs" >= @min
            ORDER BY f."DurationMs" DESC
            LIMIT @lim
            """;
        var rows = await RunAsync<SlowRow>(sql, q, ct, new NpgsqlParameter("min", Math.Max(0, minDurationMs)));
        return rows.Select(r => new SlowTransaction(r.TraceId, r.SpanId, r.Service, r.Name, Utc(r.StartTime), r.DurationMs, r.TypicalMs, r.HasError)).ToList();
    }

    // ------------------------------------------------------------------ errors
    public async Task<IReadOnlyList<ErrorGroup>> ErrorsAsync(ApmQuery q, bool mostRecentFirst, CancellationToken ct)
    {
        // Sources: exception events on spans; failed spans that carry no exception event and have no failed child
        // (the origin of the failure, not every span it bubbled through); and logs with an exception whose trace is not
        // already represented above. Messages are normalised (numbers, ids) so one bug is one group.
        var order = mostRecentFirst ? "\"LastSeen\" DESC" : "\"Occurrences\" DESC, \"LastSeen\" DESC";
        var sql = $$"""
            {{Base}}, ex AS (
                SELECT f.svc, f."ApplicationId", f."TraceId", f."StartTime" AS ts,
                       e->'attributes'->>'exception.type' AS etype,
                       e->'attributes'->>'exception.message' AS emsg,
                       e->'attributes'->>'exception.stacktrace' AS stack
                FROM f CROSS JOIN LATERAL jsonb_array_elements(f.ev) AS e
                WHERE e->>'name' = 'exception'
            ), failed AS (
                SELECT f.svc, f."ApplicationId", f."TraceId", f."StartTime" AS ts,
                       NULL::text AS etype, coalesce(nullif(f."StatusMessage", ''), f."Name") AS emsg, NULL::text AS stack
                FROM f
                WHERE f."StatusCode" = 2
                  AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(f.ev) AS x WHERE x->>'name' = 'exception')
                  AND NOT EXISTS (SELECT 1 FROM ex WHERE ex."TraceId" = f."TraceId")
                  AND NOT EXISTS (SELECT 1 FROM spans c WHERE c."OrganizationId" = @org AND c."TraceId" = f."TraceId"
                                  AND c."ParentSpanId" = f."SpanId" AND c."StatusCode" = 2)
            ), lg AS (
                SELECT coalesce(l."Service", '(unnamed)') AS svc, l."ApplicationId", l."TraceId", l."Timestamp" AS ts,
                       CASE WHEN position(':' IN fl.l1) > 0 THEN trim(left(fl.l1, position(':' IN fl.l1) - 1)) ELSE trim(fl.l1) END AS etype,
                       CASE WHEN position(':' IN fl.l1) > 0 THEN trim(substr(fl.l1, position(':' IN fl.l1) + 1)) ELSE l."Message" END AS emsg,
                       l."Exception" AS stack
                FROM logs l
                CROSS JOIN LATERAL (SELECT split_part(replace(l."Exception", E'\r', ''), E'\n', 1) AS l1) fl
                WHERE l."OrganizationId" = @org AND l."Timestamp" >= @from AND l."Timestamp" <= @to
                  AND l."Exception" IS NOT NULL
                  AND (@app::uuid IS NULL OR l."ApplicationId" = @app::uuid)
                  AND (@svc::text IS NULL OR coalesce(l."Service", '(unnamed)') = @svc::text)
                  AND (l."TraceId" IS NULL OR (l."TraceId" NOT IN (SELECT "TraceId" FROM ex) AND l."TraceId" NOT IN (SELECT "TraceId" FROM failed)))
            ), allx AS (
                SELECT 'trace' AS src, svc, "TraceId", ts, etype, emsg, stack FROM ex
                UNION ALL SELECT 'trace', svc, "TraceId", ts, etype, emsg, stack FROM failed
                UNION ALL SELECT 'log', svc, "TraceId", ts, etype, emsg, stack FROM lg
            ), g AS (
                SELECT src, svc, "TraceId", ts, coalesce(etype, '') AS etype, coalesce(emsg, '') AS emsg, stack,
                       regexp_replace(left(coalesce(emsg, ''), 300), '[0-9a-fA-F]+(-[0-9a-fA-F]+)+|[0-9]+', '#', 'g') AS norm
                FROM allx
            )
            SELECT md5(svc || '|' || etype || '|' || norm) AS "Fingerprint",
                   svc AS "Service",
                   nullif(etype, '') AS "ExceptionType",
                   (array_agg(emsg ORDER BY ts DESC))[1] AS "Message",
                   count(*) AS "Occurrences",
                   count(DISTINCT "TraceId") AS "Traces",
                   min(ts) AS "FirstSeen",
                   max(ts) AS "LastSeen",
                   (array_agg("TraceId" ORDER BY ts DESC) FILTER (WHERE "TraceId" IS NOT NULL))[1] AS "SampleTraceId",
                   (array_agg(stack ORDER BY ts DESC) FILTER (WHERE stack IS NOT NULL))[1] AS "SampleStackTrace",
                   (array_agg(src ORDER BY ts DESC))[1] AS "Source"
            FROM g
            GROUP BY svc, etype, norm
            ORDER BY {{order}}
            LIMIT @lim
            """;
        var rows = await RunAsync<ErrorRow>(sql, q, ct);
        return rows.Select(r => new ErrorGroup(r.Fingerprint, r.Service, r.ExceptionType, r.Message, r.Occurrences, r.Traces,
            Utc(r.FirstSeen), Utc(r.LastSeen), r.SampleTraceId, r.SampleStackTrace, r.Source)).ToList();
    }

    // ------------------------------------------------------------------ database
    public async Task<IReadOnlyList<DatabaseStats>> DatabasesAsync(ApmQuery q, ApmSort sort, CancellationToken ct)
    {
        // Statements are normalised (string and number literals become ?) so the same query shape groups together.
        var sql = $$"""
            {{Base}}, d AS (
                SELECT f.svc, f."DurationMs", f."StatusCode",
                       {{DbSystem}} AS dbsys,
                       coalesce(f.a->>'db.namespace', f.a->>'db.name') AS dbname,
                       left(regexp_replace(regexp_replace(regexp_replace(
                           coalesce(f.a->>'db.query.text', f.a->>'db.statement', f."Name"),
                           '''(?:[^'']|'''')*''', '?', 'g'),
                           '\m[0-9]+(\.[0-9]+)?\M', '?', 'g'),
                           '\s+', ' ', 'g'), 400) AS stmt
                FROM f
                WHERE {{DbSystem}} IS NOT NULL
            )
            SELECT dbsys AS "System", dbname AS "Database", stmt AS "Statement",
                   count(*) AS "Calls",
                   count(*) FILTER (WHERE "StatusCode" = 2) AS "Errors",
                   avg("DurationMs") AS "AvgMs",
                   percentile_cont(0.95) WITHIN GROUP (ORDER BY "DurationMs") AS "P95Ms",
                   max("DurationMs") AS "MaxMs",
                   sum("DurationMs") AS "TotalMs",
                   count(DISTINCT svc) AS "Services"
            FROM d
            GROUP BY dbsys, dbname, stmt
            ORDER BY {{Column(sort)}} DESC, stmt
            LIMIT @lim
            """;
        var rows = await RunAsync<DatabaseRow>(sql, q, ct);
        return rows.Select(r => new DatabaseStats(r.System, r.Database, r.Statement, r.Calls, r.Errors, r.AvgMs, r.P95Ms, r.MaxMs, r.TotalMs, r.Services)).ToList();
    }

    // ------------------------------------------------------------------ external services
    private const string ExternalCte = $$"""
        x AS (
            SELECT f.svc, f."DurationMs", f."StatusCode", f."StartTime",
                   coalesce(f.a->>'server.address', f.a->>'net.peer.name', f.a->>'peer.service',
                            substring(coalesce(f.a->>'url.full', f.a->>'http.url') from '^[A-Za-z][A-Za-z0-9+.-]*://([^/:?#]+)')) AS host
            FROM f
            WHERE f."Kind" = 3 AND {{DbSystem}} IS NULL AND {{NoChild}}
        )
        """;

    public async Task<IReadOnlyList<ExternalStats>> ExternalsAsync(ApmQuery q, ApmSort sort, CancellationToken ct)
    {
        var sql = $$"""
            {{Base}}, {{ExternalCte}}
            SELECT host AS "Host",
                   count(*) AS "Calls",
                   count(*) FILTER (WHERE "StatusCode" = 2) AS "Errors",
                   avg("DurationMs") AS "AvgMs",
                   percentile_cont(0.95) WITHIN GROUP (ORDER BY "DurationMs") AS "P95Ms",
                   max("DurationMs") AS "MaxMs",
                   sum("DurationMs") AS "TotalMs",
                   count(DISTINCT svc) AS "Callers",
                   max("StartTime") AS "LastSeen"
            FROM x
            WHERE host IS NOT NULL
            GROUP BY host
            ORDER BY {{Column(sort)}} DESC, host
            LIMIT @lim
            """;
        var rows = await RunAsync<ExternalRow>(sql, q, ct);
        return rows.Select(r => new ExternalStats(r.Host, r.Calls, r.Errors, r.AvgMs, r.P95Ms, r.MaxMs, r.TotalMs, r.Callers, Utc(r.LastSeen))).ToList();
    }

    // ------------------------------------------------------------------ code-level insights
    public async Task<IReadOnlyList<CodeStats>> CodeAsync(ApmQuery q, CancellationToken ct)
    {
        // Instrumented methods = internal spans and any span carrying code.* attributes. "Self" time is the span's duration
        // minus its direct children (floored at 0 because parallel children can overlap), i.e. time spent in the method itself.
        var sql = $$"""
            {{Base}}, m AS (
                SELECT f.svc, f."DurationMs", f."StatusCode", f."Name",
                       coalesce(f.a->>'code.function', f.a->>'code.function.name') AS fn,
                       f.a->>'code.namespace' AS ns,
                       nullif(concat_ws(':', f.a->>'code.filepath', coalesce(f.a->>'code.lineno', f.a->>'code.line.number')), '') AS loc,
                       greatest(0, f."DurationMs" - coalesce((
                           SELECT sum(ch."DurationMs") FROM spans ch
                           WHERE ch."OrganizationId" = @org AND ch."TraceId" = f."TraceId" AND ch."ParentSpanId" = f."SpanId"), 0)) AS self
                FROM f
                WHERE f."Kind" = 1
                   OR f.a->>'code.function' IS NOT NULL OR f.a->>'code.function.name' IS NOT NULL OR f.a->>'code.namespace' IS NOT NULL
            )
            SELECT svc AS "Service",
                   CASE WHEN fn IS NULL THEN "Name" WHEN ns IS NULL THEN fn ELSE ns || '.' || fn END AS "Name",
                   loc AS "Location",
                   count(*) AS "Calls",
                   count(*) FILTER (WHERE "StatusCode" = 2) AS "Errors",
                   avg(self) AS "AvgSelfMs",
                   percentile_cont(0.95) WITHIN GROUP (ORDER BY "DurationMs") AS "P95Ms",
                   max("DurationMs") AS "MaxMs",
                   sum(self) AS "TotalSelfMs"
            FROM m
            GROUP BY svc, 2, loc
            ORDER BY "TotalSelfMs" DESC
            LIMIT @lim
            """;
        var rows = await RunAsync<CodeRow>(sql, q, ct);
        return rows.Select(r => new CodeStats(r.Service, r.Name, r.Location, r.Calls, r.Errors, r.AvgSelfMs, r.P95Ms, r.MaxMs, r.TotalSelfMs)).ToList();
    }

    // ------------------------------------------------------------------ service map
    private const int MaxEdgesPerKind = 300;

    public async Task<ServiceMap> ServiceMapAsync(ApmQuery q, CancellationToken ct)
    {
        q = q with { Service = null, Limit = 200 };
        var services = await ServicesAsync(q, ct);

        // service -> service: a span whose parent belongs to another service. The callee side is measured.
        var interSql = $$"""
            {{Base}}
            SELECT pp.psvc AS "Source", f.svc AS "Target", count(*) AS "Calls",
                   count(*) FILTER (WHERE f."StatusCode" = 2) AS "Errors", coalesce(avg(f."DurationMs"), 0) AS "AvgMs"
            FROM f
            CROSS JOIN LATERAL (
                SELECT coalesce(p."Service", '(unnamed)') AS psvc FROM spans p
                WHERE p."OrganizationId" = @org AND p."TraceId" = f."TraceId" AND p."SpanId" = f."ParentSpanId" LIMIT 1
            ) pp
            WHERE f."ParentSpanId" IS NOT NULL AND pp.psvc <> f.svc
            GROUP BY pp.psvc, f.svc
            ORDER BY 3 DESC
            LIMIT {{MaxEdgesPerKind}}
            """;
        // service -> database, and service -> external host (only when the callee sent no spans of its own).
        var dbSql = $$"""
            {{Base}}
            SELECT f.svc AS "Source",
                   'db:' || {{DbSystem}} || coalesce(' / ' || coalesce(f.a->>'db.namespace', f.a->>'db.name'), '') AS "Target",
                   count(*) AS "Calls", count(*) FILTER (WHERE f."StatusCode" = 2) AS "Errors", coalesce(avg(f."DurationMs"), 0) AS "AvgMs"
            FROM f
            WHERE {{DbSystem}} IS NOT NULL
            GROUP BY 1, 2
            ORDER BY 3 DESC
            LIMIT {{MaxEdgesPerKind}}
            """;
        var extSql = $$"""
            {{Base}}, {{ExternalCte}}
            SELECT svc AS "Source", 'ext:' || host AS "Target", count(*) AS "Calls",
                   count(*) FILTER (WHERE "StatusCode" = 2) AS "Errors", coalesce(avg("DurationMs"), 0) AS "AvgMs"
            FROM x
            WHERE host IS NOT NULL
            GROUP BY 1, 2
            ORDER BY 3 DESC
            LIMIT {{MaxEdgesPerKind}}
            """;
        var inter = await RunAsync<EdgeRow>(interSql, q, ct);
        var dbs = await RunAsync<EdgeRow>(dbSql, q, ct);
        var exts = await RunAsync<EdgeRow>(extSql, q, ct);

        const string svcPrefix = "svc:";
        var nodes = services.ToDictionary(s => svcPrefix + s.Service,
            s => new ServiceMapNode(svcPrefix + s.Service, s.Service, ServiceMapNodeType.Service, s.Requests, s.Errors, s.AvgMs));
        var edges = new List<ServiceMapEdge>();

        void AddEdge(EdgeRow r, string target)
        {
            var source = svcPrefix + r.Source;
            if (!nodes.ContainsKey(source)) nodes[source] = new ServiceMapNode(source, r.Source, ServiceMapNodeType.Service, 0, 0, 0);
            edges.Add(new ServiceMapEdge(source, target, r.Calls, r.Errors, r.AvgMs));
        }

        foreach (var r in inter)
        {
            var target = svcPrefix + r.Target;
            if (!nodes.ContainsKey(target)) nodes[target] = new ServiceMapNode(target, r.Target, ServiceMapNodeType.Service, 0, 0, 0);
            AddEdge(r, target);
        }
        foreach (var (rows, type, prefix) in new[] { (dbs, ServiceMapNodeType.Database, "db:"), (exts, ServiceMapNodeType.External, "ext:") })
        foreach (var group in rows.GroupBy(r => r.Target))
        {
            var calls = group.Sum(r => r.Calls);
            nodes[group.Key] = new ServiceMapNode(group.Key, group.Key[prefix.Length..], type, calls, group.Sum(r => r.Errors),
                calls == 0 ? 0 : group.Sum(r => r.AvgMs * r.Calls) / calls);
            foreach (var r in group) AddEdge(r, group.Key);
        }

        return new ServiceMap(nodes.Values.ToList(), edges);
    }
}
