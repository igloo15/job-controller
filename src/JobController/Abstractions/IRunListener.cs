using JobController.Models;

namespace JobController.Abstractions;

/// <summary>
/// Hook for run lifecycle events: send alerts, update dashboards, write audit logs. Register any number of implementations
/// (<c>services.AddSingleton&lt;IRunListener, MyListener&gt;()</c>) and override only the methods you need.
/// Listeners run on the run's own task and must be quick; a listener that throws or takes longer than 10 seconds is logged and
/// skipped, and never affects the run.
/// </summary>
public interface IRunListener
{
    /// <summary>A run was created and is about to execute (after waiting its turn).</summary>
    Task OnRunStartedAsync(TaskRun run, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>A run reached a final state: <see cref="TaskRunStatus.Succeeded"/>, <see cref="TaskRunStatus.Failed"/>, <see cref="TaskRunStatus.TimedOut"/> or <see cref="TaskRunStatus.Cancelled"/>. <see cref="TaskRun.Error"/> is set on failure.</summary>
    Task OnRunCompletedAsync(TaskRun run, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>An attempt has been running longer than the task's <c>execution.warnAfter</c>. Raised once per attempt; the run is not stopped.</summary>
    Task OnRunSlowAsync(TaskRun run, TimeSpan threshold, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>A repository sync failed. The previously loaded tasks keep running.</summary>
    Task OnSyncFailedAsync(SyncStatus status, Exception exception, CancellationToken cancellationToken) => Task.CompletedTask;
}
