using JobController.Abstractions;
using JobController.Models;

namespace JobController.Sample;

/// <summary>Example <see cref="IRunListener"/>: where you would send a Slack message, page someone, or write an audit record.</summary>
internal sealed partial class ConsoleRunListener(ILogger<ConsoleRunListener> logger) : IRunListener
{
    public Task OnRunCompletedAsync(TaskRun run, CancellationToken cancellationToken)
    {
        if (run.Status is TaskRunStatus.Failed or TaskRunStatus.TimedOut)
        {
            LogFailed(logger, run.TaskId, run.Status, run.Error);
        }

        return Task.CompletedTask;
    }

    public Task OnRunSlowAsync(TaskRun run, TimeSpan threshold, CancellationToken cancellationToken)
    {
        LogSlow(logger, run.TaskId, threshold);
        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Task {TaskId} ended {Status}: {Error}")]
    private static partial void LogFailed(ILogger logger, string taskId, TaskRunStatus status, string? error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Task {TaskId} is slow (over {Threshold})")]
    private static partial void LogSlow(ILogger logger, string taskId, TimeSpan threshold);
}
