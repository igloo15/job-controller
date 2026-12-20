using JobController.Abstractions;
using JobController.Execution;
using JobController.Models;
using JobController.Runs;

namespace JobController.Scheduling;

/// <summary>Default <see cref="IJobController"/>: a read-mostly facade over the registry, run store, runner and sync service.</summary>
internal sealed class DefaultJobController(
    TaskRegistry registry,
    InMemoryRunStore runs,
    TaskRunner runner,
    RepositorySyncService sync) : IJobController
{
    public IReadOnlyList<TaskDefinition> GetTasks() => [.. registry.Entries.Select(e => e.Definition)];

    public TaskDefinition? GetTask(string taskId) => registry.Find(taskId)?.Definition;

    public IReadOnlyList<ScheduledOccurrence> GetSchedule(DateTimeOffset windowStart, DateTimeOffset windowEnd, int maxOccurrences = 10_000)
        => registry.GetSchedule(windowStart, windowEnd, maxOccurrences);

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

    public Task<Guid> TriggerAsync(string taskId, CancellationToken cancellationToken = default)
    {
        var entry = registry.Find(taskId) ?? throw new KeyNotFoundException($"Unknown task '{taskId}'.");
        if (!entry.Definition.Enabled)
        {
            throw new InvalidOperationException($"Task '{taskId}' is disabled.");
        }

        return runner.TryStart(entry.Definition, RunTrigger.Manual, out var runId) switch
        {
            StartOutcome.Started => Task.FromResult(runId),
            StartOutcome.SkippedOverlap => throw new InvalidOperationException($"Task '{taskId}' is already running and does not allow overlap."),
            _ => throw new InvalidOperationException("The host is shutting down."),
        };
    }

    public bool Cancel(Guid runId) => runner.Cancel(runId);

    public Task RefreshAsync(CancellationToken cancellationToken = default) => sync.SyncAsync(cancellationToken);

    private TaskStatusInfo BuildStatus(TaskEntry entry)
    {
        var id = entry.Definition.Id;
        var current = runs.GetActive(id);
        return new TaskStatusInfo
        {
            TaskId = id,
            State = current is not null ? TaskState.Running : entry.Definition.Enabled ? TaskState.Idle : TaskState.Disabled,
            CurrentRun = current,
            LastRun = runs.GetHistory(id, 1) is [var last] ? last : null,
            NextFireTime = registry.NextFireTime(entry),
            ValidationErrors = entry.Errors,
        };
    }

    private static TaskStatusInfo InvalidStatus(string folder, IReadOnlyList<string> errors)
        => new() { TaskId = folder, State = TaskState.Invalid, ValidationErrors = errors };
}
