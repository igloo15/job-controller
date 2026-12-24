using System.Collections.Concurrent;
using JobController.Abstractions;
using JobController.Contracts.Jobs;

namespace JobController.Storage;

/// <summary>Default <see cref="IJobStore"/>: keeps everything in process memory.</summary>
public sealed class InMemoryJobStore : IJobStore
{
    private readonly ConcurrentDictionary<Guid, JobRecord> _jobs = new();

    public Task AddAsync(JobRecord job, CancellationToken ct = default)
    {
        _jobs[job.Id] = job;
        return Task.CompletedTask;
    }

    public Task<JobRecord?> GetAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_jobs.GetValueOrDefault(id));

    public Task<IReadOnlyList<JobRecord>> ListAsync(JobState? state = null, Guid? executorId = null, CancellationToken ct = default)
    {
        IEnumerable<JobRecord> query = _jobs.Values;
        if (state is not null)
        {
            query = query.Where(j => j.State == state);
        }

        if (executorId is not null)
        {
            query = query.Where(j => j.ExecutorId == executorId);
        }

        return Task.FromResult<IReadOnlyList<JobRecord>>([.. query.OrderBy(j => j.CreatedAt)]);
    }

    public Task UpdateAsync(JobRecord job, CancellationToken ct = default) => Task.CompletedTask;

    public Task<int> RemoveFinishedBeforeAsync(DateTimeOffset cutoff, CancellationToken ct = default)
    {
        var removed = 0;
        foreach (var job in _jobs.Values)
        {
            if (job.State.IsTerminal() && job.FinishedAt < cutoff && _jobs.TryRemove(job.Id, out _))
            {
                removed++;
            }
        }

        return Task.FromResult(removed);
    }
}
