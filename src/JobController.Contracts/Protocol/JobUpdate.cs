using JobController.Contracts.Jobs;

namespace JobController.Contracts.Protocol;

/// <summary>Progress report for one job. Terminal states finish the job.</summary>
public sealed class JobUpdate
{
    public JobState State { get; init; }
    public List<string> Logs { get; init; } = [];
    public JobResult? Result { get; init; }
    public string? Error { get; init; }
}
