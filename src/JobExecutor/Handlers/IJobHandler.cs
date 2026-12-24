using JobController.Contracts.Jobs;
using JobExecutor.Execution;

namespace JobExecutor.Handlers;

/// <summary>Runs one kind of job. Exceptions are turned into failures or cancellations by <see cref="JobRunner"/>.</summary>
public interface IJobHandler
{
    JobKind Kind { get; }

    Task<JobOutcome> RunAsync(JobContext ctx, CancellationToken ct);
}
