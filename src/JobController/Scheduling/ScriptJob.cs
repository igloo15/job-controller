using JobController.Execution;
using JobController.Models;
using Quartz;

namespace JobController.Scheduling;

/// <summary>
/// The Quartz job behind every task. It only hands the firing to <see cref="TaskRunner"/> and returns at once, so a slow
/// script never occupies one of the host application's Quartz worker threads. Paused tasks are skipped here.
/// </summary>
internal sealed class ScriptJob(TaskRegistry registry, TaskRunner runner, TaskControlState control) : IJob
{
    public const string TaskIdKey = "taskId";

    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        var taskId = context.MergedJobDataMap.GetString(TaskIdKey);
        if (taskId is not null && registry.Find(taskId) is { Definition.Enabled: true } entry)
        {
            if (control.IsPaused(taskId))
            {
                JobControllerTelemetry.Skipped.Add(1, new("task", taskId), new("reason", "paused"));
            }
            else
            {
                runner.TryStart(entry, RunTrigger.Schedule, out _);
            }
        }

        return ValueTask.CompletedTask;
    }
}
