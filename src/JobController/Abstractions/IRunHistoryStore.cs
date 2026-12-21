using JobController.Models;

namespace JobController.Abstractions;

/// <summary>
/// Durable storage for finished runs, their logs and pause state. The default implementation is SQLite
/// (<see cref="Options.HistoryOptions.Mode"/>); register your own to use another database.
/// Failures are logged and never stop a task from running.
/// </summary>
public interface IRunHistoryStore
{
    /// <summary>Creates or opens the store. Called once before first use.</summary>
    Task InitializeAsync(CancellationToken cancellationToken);

    /// <summary>Stores a finished run together with its log lines.</summary>
    Task SaveRunAsync(TaskRun run, IReadOnlyList<RunLogEntry> logs, CancellationToken cancellationToken);

    /// <summary>The newest <paramref name="perTask"/> runs of every task, used to warm the in-memory history at startup.</summary>
    Task<IReadOnlyList<TaskRun>> LoadRecentRunsAsync(int perTask, CancellationToken cancellationToken);

    Task<IReadOnlyList<RunLogEntry>> GetRunLogsAsync(Guid runId, CancellationToken cancellationToken);

    Task<IReadOnlyCollection<string>> LoadPausedTasksAsync(CancellationToken cancellationToken);

    Task SetPausedAsync(string taskId, bool paused, CancellationToken cancellationToken);

    /// <summary>Deletes runs (and their logs) older than <paramref name="retainFor"/> and beyond <paramref name="maxRunsPerTask"/> per task. Zero means no limit.</summary>
    Task PurgeAsync(TimeSpan retainFor, int maxRunsPerTask, CancellationToken cancellationToken);
}
