using JobController.Models;

namespace JobController.Abstractions;

/// <summary>
/// Public API of the library: inspect loaded tasks, the overall schedule and what is running, and control tasks.
/// Inject this into your controllers, minimal APIs or health checks.
/// </summary>
public interface IJobController
{
    /// <summary>All loaded task definitions.</summary>
    IReadOnlyList<TaskDefinition> GetTasks();

    /// <summary>A single task definition, or <c>null</c> when unknown.</summary>
    TaskDefinition? GetTask(string taskId);

    /// <summary>
    /// Firings of enabled, unpaused tasks in [<paramref name="windowStart"/>, <paramref name="windowEnd"/>), ordered by time.
    /// At most <paramref name="maxOccurrences"/> (the earliest) are returned so frequent tasks cannot exhaust memory.
    /// </summary>
    IReadOnlyList<ScheduledOccurrence> GetSchedule(DateTimeOffset windowStart, DateTimeOffset windowEnd, int maxOccurrences = 10_000);

    /// <summary>State of the last repository sync (use it for health checks).</summary>
    SyncStatus GetSyncStatus();

    /// <summary>Status of one task, or <c>null</c> when unknown.</summary>
    TaskStatusInfo? GetStatus(string taskId);

    /// <summary>Status of every task, including folders that failed validation.</summary>
    IReadOnlyList<TaskStatusInfo> GetStatuses();

    /// <summary>Runs that are pending or executing right now.</summary>
    IReadOnlyList<TaskRun> GetRunningTasks();

    /// <summary>Most recent runs of a task, newest first. Served from memory (see <c>RunHistoryPerTask</c>); older runs stay in the history store.</summary>
    IReadOnlyList<TaskRun> GetHistory(string taskId, int limit = 20);

    /// <summary>A run by id (active or recent), or <c>null</c>.</summary>
    TaskRun? GetRun(Guid runId);

    /// <summary>The lines the script logged during a run, oldest first. Works for active runs (a live view) and finished ones.</summary>
    Task<IReadOnlyList<RunLogEntry>> GetRunLogsAsync(Guid runId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a task immediately, outside its schedule. Returns the new run id.
    /// Throws <see cref="KeyNotFoundException"/> for an unknown task and <see cref="InvalidOperationException"/> when the task
    /// is disabled, already running (and its overlap policy is <c>skip</c>) or the host is shutting down. Works on paused tasks.
    /// </summary>
    Task<Guid> TriggerAsync(string taskId, CancellationToken cancellationToken = default);

    /// <summary>Cancels an in-flight run. Returns <c>false</c> when the run is not active.</summary>
    bool Cancel(Guid runId);

    /// <summary>Stops a task's scheduled and startup firings until <see cref="ResumeAsync"/>. The state survives restarts. Throws <see cref="KeyNotFoundException"/> for an unknown task.</summary>
    Task PauseAsync(string taskId, CancellationToken cancellationToken = default);

    Task ResumeAsync(string taskId, CancellationToken cancellationToken = default);

    /// <summary>Fetches the repository now and reloads any changed tasks. Throws if the sync fails.</summary>
    Task RefreshAsync(CancellationToken cancellationToken = default);

    /// <summary>Asks for a sync in the background and returns immediately. Several requests coalesce into one. Failures show in <see cref="GetSyncStatus"/>.</summary>
    void RequestRefresh();
}
