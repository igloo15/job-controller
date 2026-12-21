using System.Collections.Concurrent;
using JobController.Models;
using Microsoft.Extensions.Options;

namespace JobController.Runs;

/// <summary>Tracks active runs and a bounded history per task. Thread-safe.</summary>
internal sealed class InMemoryRunStore(IOptions<Options.JobControllerOptions> options)
{
    private readonly ConcurrentDictionary<Guid, TaskRun> _active = new();
    private readonly ConcurrentDictionary<string, LinkedList<TaskRun>> _history = new();

    public void Start(TaskRun run) => _active[run.RunId] = run;

    public void Update(TaskRun run) => _active[run.RunId] = run;

    public void Complete(TaskRun run)
    {
        _active.TryRemove(run.RunId, out _);
        var list = _history.GetOrAdd(run.TaskId, _ => new LinkedList<TaskRun>());
        lock (list)
        {
            list.AddFirst(run);
            while (list.Count > options.Value.RunHistoryPerTask)
            {
                list.RemoveLast();
            }
        }
    }

    /// <summary>Loads runs recovered from persistent history (newest kept, bounded by the per-task limit).</summary>
    public void Seed(IEnumerable<TaskRun> runs)
    {
        foreach (var group in runs.GroupBy(r => r.TaskId))
        {
            var list = _history.GetOrAdd(group.Key, _ => new LinkedList<TaskRun>());
            lock (list)
            {
                foreach (var run in group.OrderBy(r => r.StartedAt))
                {
                    list.AddFirst(run);
                }

                while (list.Count > options.Value.RunHistoryPerTask)
                {
                    list.RemoveLast();
                }
            }
        }
    }

    public TaskRun? Find(Guid runId)
    {
        if (_active.TryGetValue(runId, out var active))
        {
            return active;
        }

        foreach (var list in _history.Values)
        {
            lock (list)
            {
                var found = list.FirstOrDefault(r => r.RunId == runId);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    public IReadOnlyList<TaskRun> GetActive() => [.. _active.Values.OrderBy(r => r.StartedAt)];

    public TaskRun? GetActive(string taskId) => _active.Values.FirstOrDefault(r => r.TaskId == taskId);

    public IReadOnlyList<TaskRun> GetHistory(string taskId, int limit)
    {
        if (!_history.TryGetValue(taskId, out var list))
        {
            return [];
        }

        lock (list)
        {
            return [.. list.Take(limit)];
        }
    }
}
