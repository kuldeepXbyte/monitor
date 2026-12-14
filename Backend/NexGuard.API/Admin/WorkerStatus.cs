using System.Collections.Concurrent;

namespace NexGuard.API.Admin;

public sealed record WorkerSnapshot(
    string Name, bool Enabled, int IntervalSeconds, DateTime? LastRunAt, DateTime? LastSuccessAt, string? LastError, long Runs, long Failures);

/// <summary>
/// What each background worker last did, for the admin "background jobs" view. Held in memory, so it describes this server
/// process only (a restart clears it, and with several API instances each reports for itself).
/// </summary>
public sealed class WorkerStatusRegistry
{
    private sealed class State
    {
        public bool Enabled;
        public int IntervalSeconds;
        public DateTime? LastRunAt, LastSuccessAt;
        public string? LastError;
        public long Runs, Failures;
    }

    private readonly ConcurrentDictionary<string, State> _workers = new();

    public void Register(string name, bool enabled, int intervalSeconds)
    {
        var s = _workers.GetOrAdd(name, _ => new State());
        lock (s) { s.Enabled = enabled; s.IntervalSeconds = intervalSeconds; }
    }

    public void Success(string name)
    {
        var s = _workers.GetOrAdd(name, _ => new State());
        lock (s) { s.Runs++; s.LastRunAt = s.LastSuccessAt = DateTime.UtcNow; s.LastError = null; }
    }

    public void Failure(string name, Exception ex)
    {
        var s = _workers.GetOrAdd(name, _ => new State());
        var text = $"{ex.GetType().Name}: {ex.Message}";
        lock (s) { s.Runs++; s.Failures++; s.LastRunAt = DateTime.UtcNow; s.LastError = text.Length <= 300 ? text : text[..300]; }
    }

    public IReadOnlyList<WorkerSnapshot> Snapshot() => _workers.OrderBy(w => w.Key).Select(w =>
    {
        lock (w.Value) return new WorkerSnapshot(w.Key, w.Value.Enabled, w.Value.IntervalSeconds, w.Value.LastRunAt, w.Value.LastSuccessAt, w.Value.LastError, w.Value.Runs, w.Value.Failures);
    }).ToList();
}
