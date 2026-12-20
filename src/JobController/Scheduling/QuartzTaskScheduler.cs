using JobController.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quartz;

namespace JobController.Scheduling;

/// <summary>
/// Mirrors the task set into the <b>host's</b> Quartz scheduler. Everything this class creates lives in the
/// <see cref="TriggerFactory.Group"/> job group; jobs outside it are never touched.
/// </summary>
internal sealed partial class QuartzTaskScheduler(
    IServiceProvider services,
    IOptions<JobControllerOptions> options,
    ILogger<QuartzTaskScheduler> logger)
{
    /// <summary>Applies an incremental change set.</summary>
    public async Task ApplyAsync(RegistryDiff diff, CancellationToken ct)
    {
        var scheduler = await GetSchedulerAsync(ct).ConfigureAwait(false);
        foreach (var id in diff.Removed)
        {
            await scheduler.DeleteJob(TriggerFactory.JobKey(id), ct).ConfigureAwait(false);
        }

        foreach (var entry in diff.Added.Concat(diff.Changed))
        {
            if (entry.Definition.Enabled)
            {
                await ScheduleAsync(scheduler, entry, ct).ConfigureAwait(false);
            }
            else
            {
                await scheduler.DeleteJob(TriggerFactory.JobKey(entry.Definition.Id), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Makes the scheduler match <paramref name="all"/> exactly, including deleting orphaned jobs left behind in a persistent
    /// job store by a previous process. Used on first sync and to recover from a failed incremental apply.
    /// </summary>
    public async Task ReconcileAllAsync(IReadOnlyCollection<TaskEntry> all, CancellationToken ct)
    {
        var scheduler = await GetSchedulerAsync(ct).ConfigureAwait(false);
        var wanted = all.Where(e => e.Definition.Enabled).ToDictionary(e => e.Definition.Id, StringComparer.Ordinal);

        foreach (var key in await scheduler.GetJobKeys(GroupMatcher<JobKey>.GroupEquals(TriggerFactory.Group), ct).ConfigureAwait(false))
        {
            if (!wanted.ContainsKey(key.Name))
            {
                await scheduler.DeleteJob(key, ct).ConfigureAwait(false);
            }
        }

        foreach (var entry in wanted.Values)
        {
            await ScheduleAsync(scheduler, entry, ct).ConfigureAwait(false);
        }

        LogReconciled(logger, wanted.Count);
    }

    private static async ValueTask ScheduleAsync(IScheduler scheduler, TaskEntry entry, CancellationToken ct)
    {
        var def = entry.Definition;
        var job = JobBuilder.Create<ScriptJob>()
            .WithIdentity(TriggerFactory.JobKey(def.Id))
            .UsingJobData(ScriptJob.TaskIdKey, def.Id)
            .Build();
        var trigger = TriggerFactory.Build(def, entry.ScheduleBase);
        await scheduler.ScheduleJob(job, new HashSet<ITrigger> { trigger }, new ScheduleJobOptions { Replace = true }, ct).ConfigureAwait(false);
    }

    private async Task<IScheduler> GetSchedulerAsync(CancellationToken ct)
    {
        var factory = services.GetService(typeof(ISchedulerFactory)) as ISchedulerFactory
            ?? throw new InvalidOperationException(
                "JobController schedules its tasks on the host's Quartz.NET scheduler, but Quartz is not registered. " +
                "Call services.AddQuartz() and services.AddQuartzHostedService() in the host application.");

        var name = options.Value.SchedulerName;
        var scheduler = name is null
            ? await factory.GetScheduler(ct).ConfigureAwait(false)
            : await factory.LookupScheduler(name, ct).ConfigureAwait(false);

        return scheduler ?? throw new InvalidOperationException($"Quartz scheduler '{name}' was not found.");
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Quartz reconciled: {Count} task(s) scheduled")]
    private static partial void LogReconciled(ILogger logger, int count);
}
