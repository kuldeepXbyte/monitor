using System.Globalization;
using System.Text;
using System.Text.Json;
using NexGuard.Domain;

namespace NexGuard.API.Logs;

/// <summary>Serialises log rows for download. Pure functions.</summary>
public static class LogExport
{
    public const string CsvHeader = "timestamp,level,application_id,service,host,environment,message,exception,trace_id,span_id,properties";

    public static string CsvRow(LogEntry l) => string.Join(',',
        Cell(DateTime.SpecifyKind(l.Timestamp, DateTimeKind.Utc).ToString("o", CultureInfo.InvariantCulture)),
        Cell(l.Level.ToString()),
        Cell(l.ApplicationId.ToString()),
        Cell(l.Service), Cell(l.Host), Cell(l.Environment), Cell(l.Message), Cell(l.Exception), Cell(l.TraceId), Cell(l.SpanId),
        Cell(l.PropertiesJson));

    public static string NdjsonRow(LogEntry l) => JsonSerializer.Serialize(new
    {
        timestamp = DateTime.SpecifyKind(l.Timestamp, DateTimeKind.Utc),
        level = l.Level.ToString(),
        applicationId = l.ApplicationId,
        service = l.Service,
        host = l.Host,
        environment = l.Environment,
        message = l.Message,
        exception = l.Exception,
        traceId = l.TraceId,
        spanId = l.SpanId,
        properties = l.PropertiesJson is null ? (JsonElement?)null : JsonSerializer.Deserialize<JsonElement>(l.PropertiesJson),
    });

    /// <summary>
    /// RFC 4180 quoting, plus a guard against spreadsheet formula injection: log text is attacker-influenced, and a cell
    /// starting with = + - @ (or a tab/CR) would run as a formula when the file is opened in Excel, so it gets a leading apostrophe.
    /// </summary>
    internal static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        if (value.AsSpan().IndexOfAny(",\"\r\n") < 0) return value;
        return new StringBuilder(value.Length + 2).Append('"').Append(value.Replace("\"", "\"\"")).Append('"').ToString();
    }
}
