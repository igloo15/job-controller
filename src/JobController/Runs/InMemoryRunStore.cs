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
