using JobController.Abstractions;
using JobController.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace JobController.History;

/// <summary>Provider-neutral EF Core implementation of <see cref="IRunHistoryStore"/>. Every call uses its own short-lived context.</summary>
internal abstract class EfRunHistoryStore(Func<DbContext> create) : IRunHistoryStore
{
    public abstract Task InitializeAsync(CancellationToken cancellationToken);

    protected DbContext Create() => create();

    public async Task SaveRunAsync(TaskRun run, IReadOnlyList<RunLogEntry> logs, CancellationToken cancellationToken)
    {
        await using var db = Create();
        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var row = await db.Set<RunRow>().FindAsync([run.RunId], cancellationToken).ConfigureAwait(false);
        if (row is null)
        {
            row = new RunRow { RunId = run.RunId };
            db.Set<RunRow>().Add(row);
        }
        else
        {
            await db.Set<LogRow>().Where(l => l.RunId == run.RunId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        row.TaskId = run.TaskId;
        row.Status = (int)run.Status;
        row.Trigger = (int)run.Trigger;
        row.StartedTicks = run.StartedAt.UtcTicks;
        row.CompletedTicks = run.CompletedAt?.UtcTicks;
        row.Attempt = run.Attempt;
        row.Revision = run.Revision;
        row.Output = run.Output;
        row.Error = run.Error;

        db.Set<LogRow>().AddRange(logs.Select(l => new LogRow
        {
            RunId = run.RunId,
            TimeTicks = l.Time.UtcTicks,
            Level = (int)l.Level,
            Message = l.Message,
            Attempt = l.Attempt,
        }));

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TaskRun>> LoadRecentRunsAsync(int perTask, CancellationToken cancellationToken)
    {
        await using var db = Create();
        var result = new List<TaskRun>();
        var taskIds = await db.Set<RunRow>().Select(r => r.TaskId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var taskId in taskIds)
        {
            var rows = await db.Set<RunRow>().AsNoTracking()
                .Where(r => r.TaskId == taskId)
                .OrderByDescending(r => r.StartedTicks)
                .Take(perTask)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            result.AddRange(rows.Select(ToRun));
        }

        return result;
    }

    public async Task<IReadOnlyList<RunLogEntry>> GetRunLogsAsync(Guid runId, CancellationToken cancellationToken)
    {
        await using var db = Create();
        var rows = await db.Set<LogRow>().AsNoTracking().Where(l => l.RunId == runId).OrderBy(l => l.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(l => new RunLogEntry(new DateTimeOffset(l.TimeTicks, TimeSpan.Zero), (LogLevel)l.Level, l.Message, l.Attempt))];
    }

    public async Task<IReadOnlyCollection<string>> LoadPausedTasksAsync(CancellationToken cancellationToken)
    {
        await using var db = Create();
        return await db.Set<PausedRow>().AsNoTracking().Select(p => p.TaskId).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SetPausedAsync(string taskId, bool paused, CancellationToken cancellationToken)
    {
        await using var db = Create();
        if (paused)
        {
            var row = await db.Set<PausedRow>().FindAsync([taskId], cancellationToken).ConfigureAwait(false);
            if (row is null)
            {
                db.Set<PausedRow>().Add(new PausedRow { TaskId = taskId, ChangedTicks = DateTimeOffset.UtcNow.UtcTicks });
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            await db.Set<PausedRow>().Where(p => p.TaskId == taskId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task PurgeAsync(TimeSpan retainFor, int maxRunsPerTask, CancellationToken cancellationToken)
    {
        await using var db = Create();

        if (retainFor > TimeSpan.Zero)
        {
            var cutoff = DateTimeOffset.UtcNow.Subtract(retainFor).UtcTicks;
            await db.Set<RunRow>().Where(r => r.StartedTicks < cutoff).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        if (maxRunsPerTask > 0)
        {
            var taskIds = await db.Set<RunRow>().Select(r => r.TaskId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var taskId in taskIds)
            {
                var excess = await db.Set<RunRow>().Where(r => r.TaskId == taskId)
                    .OrderByDescending(r => r.StartedTicks).Skip(maxRunsPerTask).Select(r => r.RunId)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                if (excess.Count > 0)
                {
                    await db.Set<RunRow>().Where(r => excess.Contains(r.RunId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        // Logs of deleted runs.
        await db.Set<LogRow>().Where(l => !db.Set<RunRow>().Any(r => r.RunId == l.RunId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static TaskRun ToRun(RunRow r) => new()
    {
        RunId = r.RunId,
        TaskId = r.TaskId,
        Status = (TaskRunStatus)r.Status,
        Trigger = (RunTrigger)r.Trigger,
        StartedAt = new DateTimeOffset(r.StartedTicks, TimeSpan.Zero),
        CompletedAt = r.CompletedTicks is { } c ? new DateTimeOffset(c, TimeSpan.Zero) : null,
        Attempt = r.Attempt,
        Revision = r.Revision,
        Output = r.Output,
        Error = r.Error,
    };
}
