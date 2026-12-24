using JobController.Contracts.Jobs;

namespace JobController.Abstractions;

/// <summary>Filter for <see cref="IJobController.ListJobsAsync"/>.</summary>
public sealed class JobFilter
{
    public JobState? State { get; init; }
    public string? Tag { get; init; }
    public Guid? ExecutorId { get; init; }
}
