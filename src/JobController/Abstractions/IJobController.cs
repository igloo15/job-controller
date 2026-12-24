using JobController.Contracts.Executors;
using JobController.Contracts.Jobs;

namespace JobController.Abstractions;

/// <summary>The control plane API an application uses to add jobs and observe jobs and executors.</summary>
public interface IJobController
{
    /// <summary>Queues a job. Throws <see cref="ArgumentException"/> if the submission is invalid.</summary>
    Task<JobInfo> SubmitAsync(JobSubmission submission, CancellationToken ct = default);

    Task<JobInfo?> GetJobAsync(Guid jobId, CancellationToken ct = default);

    Task<IReadOnlyList<JobInfo>> ListJobsAsync(JobFilter? filter = null, CancellationToken ct = default);

    /// <summary>Returns log lines starting at <paramref name="offset"/>, or null when the job is unknown.</summary>
    Task<JobLogPage?> GetLogsAsync(Guid jobId, int offset = 0, CancellationToken ct = default);

    /// <summary>
    /// Cancels a queued job immediately, or asks the executor running it to stop.
    /// Returns false when the job is unknown or already finished.
    /// </summary>
    Task<bool> CancelAsync(Guid jobId, CancellationToken ct = default);

    Task<IReadOnlyList<ExecutorInfo>> GetExecutorsAsync(CancellationToken ct = default);

    Task<ExecutorInfo?> GetExecutorAsync(Guid executorId, CancellationToken ct = default);

    /// <summary>Waits until the job reaches a terminal state and returns it.</summary>
    Task<JobInfo> WaitForCompletionAsync(Guid jobId, CancellationToken ct = default);
}
