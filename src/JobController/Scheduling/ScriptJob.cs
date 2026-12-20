using JobController.Execution;
using JobController.Models;
using Quartz;

namespace JobController.Scheduling;

/// <summary>
/// The Quartz job behind every task. It only hands the firing to <see cref="TaskRunner"/> and returns at once, so a slow
/// script never occupies one of the host application's Quartz worker threads.
/// </summary>
internal sealed class ScriptJob(TaskRegistry registry, TaskRunner runner) : IJob
{
    public const string TaskIdKey = "taskId";

    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        var taskId = context.MergedJobDataMap.GetString(TaskIdKey);
        if (taskId is not null && registry.Find(taskId) is { Definition.Enabled: true } entry)
        {
            runner.TryStart(entry.Definition, RunTrigger.Schedule, out _);
        }

        return ValueTask.CompletedTask;
    }
}
