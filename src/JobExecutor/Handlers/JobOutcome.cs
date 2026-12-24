using JobController.Contracts.Jobs;

namespace JobExecutor.Handlers;

/// <summary>How a handler finished.</summary>
public sealed record JobOutcome(JobState State, JobResult? Result = null, string? Error = null);
