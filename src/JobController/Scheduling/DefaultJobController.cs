using JobController.Abstractions;
using JobController.Execution;
using JobController.Models;
using JobController.Runs;

namespace JobController.Scheduling;

/// <summary>Default <see cref="IJobController"/>: a facade over the registry, run store, runner, control state and sync service.</summary>
internal sealed class DefaultJobController(
    TaskRegistry registry,
    InMemoryRunStore runs,
    TaskRunner runner,
    TaskControlState control,
    IRunHistoryStore history,
    RepositorySyncService sync) : IJobController
{
    public IReadOnlyList<TaskDefinition> GetTasks() => [.. registry.Entries.Select(e => e.Definition)];

    public TaskDefinition? GetTask(string taskId) => registry.Find(taskId)?.Definition;

    public IReadOnlyList<ScheduledOccurrence> GetSchedule(DateTimeOffset windowStart, DateTimeOffset windowEnd, int maxOccurrences = 10_000)
        => registry.GetSchedule(windowStart, windowEnd, maxOccurrences, id => !control.IsPaused(id));

    public SyncStatus GetSyncStatus() => sync.Status;

    public TaskStatusInfo? GetStatus(string taskId)
    {
        if (registry.Find(taskId) is { } entry)
        {
            return BuildStatus(entry);
        }

        return registry.Invalid.TryGetValue(taskId, out var errors) ? InvalidStatus(taskId, errors) : null;
    }

    public IReadOnlyList<TaskStatusInfo> GetStatuses()
        => [.. registry.Entries.Select(BuildStatus),
            .. registry.Invalid.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => InvalidStatus(kv.Key, kv.Value))];

    public IReadOnlyList<TaskRun> GetRunningTasks() => runs.GetActive();

    public IReadOnlyList<TaskRun> GetHistory(string taskId, int limit = 20) => runs.GetHistory(taskId, limit);

    public TaskRun? GetRun(Guid runId) => runs.Find(runId);

    public async Task<IReadOnlyList<RunLogEntry>> GetRunLogsAsync(Guid runId, CancellationToken cancellationToken = default)
        => runner.GetActiveLogs(runId) ?? await history.GetRunLogsAsync(runId, cancellationToken).ConfigureAwait(false);

    public Task<Guid> TriggerAsync(string taskId, CancellationToken cancellationToken = default)
    {
        var entry = registry.Find(taskId) ?? throw new KeyNotFoundException($"Unknown task '{taskId}'.");
        if (!entry.Definition.Enabled)
        {
            throw new InvalidOperationException($"Task '{taskId}' is disabled.");
        }

        return runner.TryStart(entry, RunTrigger.Manual, out var runId) switch
        {
            StartOutcome.Started => Task.FromResult(runId),
            StartOutcome.SkippedOverlap => throw new InvalidOperationException($"Task '{taskId}' is already running and its overlap policy does not allow another run."),
            _ => throw new InvalidOperationException("The host is shutting down."),
        };
    }

    public bool Cancel(Guid runId) => runner.Cancel(runId);

    public Task PauseAsync(string taskId, CancellationToken cancellationToken = default) => SetPausedAsync(taskId, true, cancellationToken);

    public Task ResumeAsync(string taskId, CancellationToken cancellationToken = default) => SetPausedAsync(taskId, false, cancellationToken);

    public Task RefreshAsync(CancellationToken cancellationToken = default) => sync.SyncAsync(cancellationToken);

    public void RequestRefresh() => sync.RequestSync();

    private Task SetPausedAsync(string taskId, bool paused, CancellationToken ct)
        => registry.Find(taskId) is null
            ? throw new KeyNotFoundException($"Unknown task '{taskId}'.")
            : control.SetPausedAsync(taskId, paused, ct);

    private TaskStatusInfo BuildStatus(TaskEntry entry)
    {
        var id = entry.Definition.Id;
        var current = runs.GetActive(id);
        var paused = control.IsPaused(id);
        return new TaskStatusInfo
        {
            TaskId = id,
            State = current is not null ? TaskState.Running : paused ? TaskState.Paused : entry.Definition.Enabled ? TaskState.Idle : TaskState.Disabled,
            CurrentRun = current,
            LastRun = runs.GetHistory(id, 1) is [var last] ? last : null,
            NextFireTime = paused ? null : registry.NextFireTime(entry),
            ValidationErrors = entry.Errors,
        };
    }

    private static TaskStatusInfo InvalidStatus(string folder, IReadOnlyList<string> errors)
        => new() { TaskId = folder, State = TaskState.Invalid, ValidationErrors = errors };
}
