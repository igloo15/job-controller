using JobController.Contracts.Jobs;

namespace JobController.Contracts.Protocol;

public sealed class RunningJobStatus
{
    public Guid JobId { get; init; }
    public JobState State { get; init; }
}
