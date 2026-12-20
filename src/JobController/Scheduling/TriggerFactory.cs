using JobController.Models;
using Quartz;

namespace JobController.Scheduling;

/// <summary>Builds the Quartz trigger for a task. The same builder serves scheduling and schedule previews so they always agree.</summary>
internal static class TriggerFactory
{
    /// <summary>Job group owned by this library; nothing else in the host's scheduler may use it.</summary>
    public const string Group = "JobController";

    public static JobKey JobKey(string taskId) => new(taskId, Group);

    /// <param name="def">An enabled task whose schedule has been validated by the loader.</param>
    /// <param name="scheduleBase">Anchor time: the start of a cron trigger, and (plus one interval) of an interval trigger.</param>
    public static ITrigger Build(TaskDefinition def, DateTimeOffset scheduleBase)
    {
        var s = def.Schedule;
        var builder = TriggerBuilder.Create().WithIdentity(def.Id, Group).ForJob(JobKey(def.Id));

        if (s.Cron is not null)
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(s.TimeZone);
            builder
                .WithCronSchedule(s.Cron, x => x.InTimeZone(zone).WithMisfireInstruction(CronTriggerMisfireInstruction.DoNothing))
                .StartAt(s.StartAt ?? scheduleBase);
        }
        else
        {
            var interval = s.Interval ?? throw new InvalidOperationException($"Task '{def.Id}' has neither cron nor interval.");
            builder
                .WithSimpleSchedule(x => x.WithInterval(interval).RepeatForever().WithMisfireInstruction(SimpleTriggerMisfireInstruction.NextWithRemainingCount))
                .StartAt(s.StartAt ?? scheduleBase + interval);
        }

        if (s.EndAt is { } end)
        {
            builder.EndAt(end);
        }

        return builder.Build();
    }
}
