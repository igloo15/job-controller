using System.Collections.Concurrent;
using JobController.Abstractions;
using JobController.Models;

namespace JobController.History;

/// <summary>Keeps logs and pause state in memory only (<see cref="Options.HistoryMode.Memory"/>). Lost on restart.</summary>
internal sealed class InMemoryRunHistoryStore : IRunHistoryStore
{
    private const int MaxRunsWithLogs = 500;

    private readonly ConcurrentDictionary<Guid, IReadOnlyList<RunLogEntry>> _logs = new();
    private readonly ConcurrentQueue<Guid> _order = new();
    private readonly ConcurrentDictionary<string, byte> _paused = new();

    public Task InitializeAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task SaveRunAsync(TaskRun run, IReadOnlyList<RunLogEntry> logs, CancellationToken cancellationToken)
    {
        _logs[run.RunId] = logs;
        _order.Enqueue(run.RunId);
        while (_order.Count > MaxRunsWithLogs && _order.TryDequeue(out var old))
        {
            _logs.TryRemove(old, out _);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<TaskRun>> LoadRecentRunsAsync(int perTask, CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<TaskRun>>([]);

    public Task<IReadOnlyList<RunLogEntry>> GetRunLogsAsync(Guid runId, CancellationToken cancellationToken)
        => Task.FromResult(_logs.GetValueOrDefault(runId) ?? []);

    public Task<IReadOnlyCollection<string>> LoadPausedTasksAsync(CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyCollection<string>>([.. _paused.Keys]);

    public Task SetPausedAsync(string taskId, bool paused, CancellationToken cancellationToken)
    {
        if (paused)
        {
            _paused[taskId] = 0;
        }
        else
        {
            _paused.TryRemove(taskId, out _);
        }

        return Task.CompletedTask;
    }

    public Task PurgeAsync(TimeSpan retainFor, int maxRunsPerTask, CancellationToken cancellationToken) => Task.CompletedTask;
}
