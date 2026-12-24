using JobController.Contracts.Jobs;
using JobController.Storage;

namespace JobController.Abstractions;

/// <summary>
/// Persistence for jobs. The default implementation is in memory; replace it to survive controller restarts.
/// The controller serialises all access, so implementations need no extra locking for correctness.
/// </summary>
public interface IJobStore
{
    Task AddAsync(JobRecord job, CancellationToken ct = default);
    Task<JobRecord?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>Lists jobs, optionally restricted by state or executor.</summary>
    Task<IReadOnlyList<JobRecord>> ListAsync(JobState? state = null, Guid? executorId = null, CancellationToken ct = default);

    /// <summary>Persists changes made to a record previously returned by this store.</summary>
    Task UpdateAsync(JobRecord job, CancellationToken ct = default);

    /// <summary>Deletes finished jobs whose <see cref="JobRecord.FinishedAt"/> is before the cutoff.</summary>
    Task<int> RemoveFinishedBeforeAsync(DateTimeOffset cutoff, CancellationToken ct = default);
}
