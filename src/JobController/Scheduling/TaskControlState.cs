using JobController.Abstractions;

namespace JobController.Scheduling;

/// <summary>Which tasks are paused. Held in memory for fast checks on every firing and persisted through <see cref="IRunHistoryStore"/>.</summary>
internal sealed class TaskControlState(IRunHistoryStore store)
{
    private readonly HashSet<string> _paused = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    public bool IsPaused(string taskId)
    {
        lock (_gate)
        {
            return _paused.Contains(taskId);
        }
    }

    public void Load(IEnumerable<string> paused)
    {
        lock (_gate)
        {
            _paused.UnionWith(paused);
        }
    }

    public async Task SetPausedAsync(string taskId, bool paused, CancellationToken ct)
    {
        lock (_gate)
        {
            _ = paused ? _paused.Add(taskId) : _paused.Remove(taskId);
        }

        await store.SetPausedAsync(taskId, paused, ct).ConfigureAwait(false);
    }
}
