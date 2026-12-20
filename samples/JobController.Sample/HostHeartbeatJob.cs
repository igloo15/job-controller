using Quartz;

namespace JobController.Sample;

/// <summary>A job that belongs to the host application, to show it keeps running alongside the task jobs.</summary>
public sealed class HostHeartbeatJob(ILogger<HostHeartbeatJob> logger) : IJob
{
    public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken)
    {
        logger.LogInformation("Host Quartz job is alive (JobController tasks share this scheduler)");
        return ValueTask.CompletedTask;
    }
}
