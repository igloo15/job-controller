using JobController.Models;

namespace JobController.Abstractions;

/// <summary>
/// Public API of the library: inspect loaded tasks, the overall schedule and what is running.
/// Inject this into your controllers, minimal APIs or health checks.
/// </summary>
public interface IJobController
{
    /// <summary>All loaded task definitions.</summary>
    IReadOnlyList<TaskDefinition> GetTasks();

    /// <summary>A single task definition, or <c>null</c> when unknown.</summary>
    TaskDefinition? GetTask(string taskId);

    /// <summary>
    /// Firings of enabled tasks in [<paramref name="windowStart"/>, <paramref name="windowEnd"/>), ordered by time.
    /// At most <paramref name="maxOccurrences"/> (the earliest) are returned so frequent tasks cannot exhaust memory.
    /// </summary>
    IReadOnlyList<ScheduledOccurrence> GetSchedule(DateTimeOffset windowStart, DateTimeOffset windowEnd, int maxOccurrences = 10_000);

    /// <summary>State of the last repository sync (use it for health checks).</summary>
    SyncStatus GetSyncStatus();

    /// <summary>Status of one task, or <c>null</c> when unknown.</summary>
    TaskStatusInfo? GetStatus(string taskId);

    /// <summary>Status of every task.</summary>
    IReadOnlyList<TaskStatusInfo> GetStatuses();

    /// <summary>Runs that are executing right now.</summary>
    IReadOnlyList<TaskRun> GetRunningTasks();

    /// <summary>Most recent runs of a task, newest first.</summary>
    IReadOnlyList<TaskRun> GetHistory(string taskId, int limit = 20);

    /// <summary>
    /// Starts a task immediately, outside its schedule. Returns the new run id.
    /// Throws <see cref="KeyNotFoundException"/> for an unknown task and <see cref="InvalidOperationException"/> when the task
    /// is disabled, already running (and overlap is not allowed) or the host is shutting down.
    /// </summary>
    Task<Guid> TriggerAsync(string taskId, CancellationToken cancellationToken = default);

    /// <summary>Cancels an in-flight run. Returns <c>false</c> when the run is not active.</summary>
    bool Cancel(Guid runId);

    /// <summary>Fetches the repository now and reloads any changed tasks.</summary>
    Task RefreshAsync(CancellationToken cancellationToken = default);
}
