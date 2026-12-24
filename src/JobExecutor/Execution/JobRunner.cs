using System.Collections.Concurrent;
using JobController.Contracts.Jobs;
using JobController.Contracts.Protocol;
using JobExecutor.Client;
using JobExecutor.Configuration;
using JobExecutor.Handlers;
using Microsoft.Extensions.Options;

namespace JobExecutor.Execution;

/// <summary>Runs assigned jobs in the background (each in its own workspace) and reports their progress to the controller.</summary>
public sealed class JobRunner(IOptions<ExecutorOptions> options, ControllerClient client, IEnumerable<IJobHandler> handlers, ILogger<JobRunner> logger)
    : IDisposable
{
    private const int LogBatchSize = 500;
    private const int MaxReportAttempts = 12;

    private readonly ExecutorOptions _options = options.Value;
    private readonly Dictionary<JobKind, IJobHandler> _handlers = handlers.ToDictionary(h => h.Kind);
    private readonly ConcurrentDictionary<Guid, RunningJob> _jobs = new();
    private readonly CancellationTokenSource _shutdown = new();
    private TaskCompletionSource _changed = NewSignal();

    /// <summary>Jobs still executing or still reporting their final result.</summary>
    public int ActiveCount => _jobs.Count;

    /// <summary>Completes the next time a job finishes.</summary>
    public Task Changed => _changed.Task;

    public void Dispose() => _shutdown.Dispose();

    public IReadOnlyList<RunningJobStatus> Snapshot() =>
        [.. _jobs.Values.Select(j => new RunningJobStatus { JobId = j.Id, State = JobState.Running })];

    public void Start(JobAssignment assignment)
    {
        var job = new RunningJob(assignment.JobId);
        if (!_jobs.TryAdd(job.Id, job))
        {
            logger.LogDebug("Job {JobId} is already running; ignoring the duplicate assignment.", job.Id);
            return;
        }

        job.Task = Task.Run(() => RunAsync(job, assignment));
    }

    public void Cancel(Guid jobId)
    {
        if (_jobs.TryGetValue(jobId, out var job))
        {
            job.CancelRequested = true;
            job.Cancel();
        }
        else
        {
            logger.LogDebug("Asked to cancel job {JobId}, which is not running here.", jobId);
        }
    }

    /// <summary>Aborts everything without reporting (the controller re-queues jobs it loses) and waits briefly.</summary>
    public async Task AbortAllAsync()
    {
        await _shutdown.CancelAsync();
        try
        {
            await Task.WhenAll(_jobs.Values.Select(j => j.Task ?? Task.CompletedTask)).WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (TimeoutException)
        {
            logger.LogWarning("{Count} job(s) did not stop within 10s of the shutdown request.", _jobs.Count);
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private async Task RunAsync(RunningJob job, JobAssignment assignment)
    {
        var id = assignment.JobId;
        var submission = assignment.Job;
        var workspace = Path.Combine(_options.WorkRoot, id.ToString("N"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        using var timeout = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, timeout.Token);
        job.Cancel = cts.Cancel;
        timeout.CancelAfter(TimeoutPolicy.Resolve(_options, submission.TimeoutSeconds, null, submission.Kind == JobKind.Ai ? "ai" : null));

        var logs = new LogBuffer();
        var vars = JobVariables.Create(assignment, _options, client.ExecutorId, DateTimeOffset.UtcNow, workspace, Path.Combine(workspace, "repo"));
        var ctx = new JobContext(id, assignment.Name, submission, workspace, _options, vars, logs.Add, t => timeout.CancelAfter(t), logger);
        using var flusher = new CancellationTokenSource();
        var flushTask = FlushLoopAsync(id, logs, flusher.Token);

        JobOutcome outcome;
        try
        {
            Directory.CreateDirectory(workspace);
            ctx.WriteContextFiles();
            ctx.Log($"Job {id} (attempt {assignment.Attempt}) started on {_options.Name}");
            logger.LogInformation("Job {JobId} ({Name}, {Kind}) started, attempt {Attempt}.", id, assignment.Name, submission.Kind, assignment.Attempt);
            outcome = _handlers.TryGetValue(submission.Kind, out var handler)
                ? await handler.RunAsync(ctx, linked.Token)
                : new JobOutcome(JobState.Failed, Error: $"This executor cannot run '{submission.Kind}' jobs.");
        }
        catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
        {
            logger.LogWarning("Job {JobId} aborted by shutdown; the controller will re-queue it.", id);
            await StopFlusherAsync(flusher, flushTask);
            Finish(job);
            return;
        }
        catch (OperationCanceledException)
        {
            outcome = job.CancelRequested
                ? new JobOutcome(JobState.Cancelled, Error: "Cancelled.")
                : new JobOutcome(JobState.TimedOut, Error: "Timed out.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Job {JobId} failed.", id);
            outcome = new JobOutcome(JobState.Failed, Error: ctx.Redactor.Redact(ex.Message));
        }

        await StopFlusherAsync(flusher, flushTask);
        ctx.Log($"Job finished: {outcome.State}");
        logger.LogInformation("Job {JobId} finished: {State}.", id, outcome.State);
        await SendFinalAsync(id, logs, outcome);
        Finish(job);

        if (!_options.KeepWorkspaces)
        {
            DeleteWorkspace(workspace);
        }
    }

    private void Finish(RunningJob job)
    {
        _jobs.TryRemove(job.Id, out _);
        Interlocked.Exchange(ref _changed, NewSignal()).TrySetResult();
    }

    private static async Task StopFlusherAsync(CancellationTokenSource flusher, Task flushTask)
    {
        await flusher.CancelAsync();
        await flushTask;
    }

    private async Task FlushLoopAsync(Guid id, LogBuffer logs, CancellationToken stop)
    {
        // The first update (even with no logs) tells the controller the job is Running.
        var first = true;
        while (!stop.IsCancellationRequested)
        {
            var pause = TimeSpan.FromMilliseconds(_options.LogFlushMilliseconds);
            try
            {
                var lines = logs.Peek(LogBatchSize);
                if (first || lines.Count > 0)
                {
                    if (await client.UpdateAsync(id, new JobUpdate { State = JobState.Running, Logs = lines }, stop))
                    {
                        logs.Drop(lines.Count);
                    }

                    first = false;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break; // the job is over; SendFinalAsync delivers whatever is left
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not send progress for job {JobId}; will retry.", id);
                pause = TimeSpan.FromSeconds(2);
            }

            await Task.Delay(pause, stop).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task SendFinalAsync(Guid id, LogBuffer logs, JobOutcome outcome)
    {
        var delay = TimeSpan.FromSeconds(1);
        for (var attempt = 1; attempt <= MaxReportAttempts && !_shutdown.IsCancellationRequested; attempt++)
        {
            try
            {
                await SendBatchesAsync(id, logs, outcome);
                return;
            }
            catch (UnauthorizedException)
            {
                logger.LogWarning("Controller no longer recognises this executor; dropping result of job {JobId}.", id);
                return;
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning("Could not report result of job {JobId} (attempt {Attempt}/{Max}): {Message}", id, attempt, MaxReportAttempts, ex.Message);
                logger.LogDebug(ex, "Report failure details for job {JobId}.", id);
                await Task.Delay(delay, _shutdown.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
            }
        }

        logger.LogError("The result of job {JobId} was not delivered; the controller will treat the job as lost.", id);
    }

    /// <summary>Sends the remaining logs in batches, the terminal state with the last batch. Returns when delivered or no longer wanted.</summary>
    private async Task SendBatchesAsync(Guid id, LogBuffer logs, JobOutcome outcome)
    {
        bool delivered;
        do
        {
            var lines = logs.Peek(LogBatchSize);
            delivered = lines.Count == logs.Count;
            var update = delivered
                ? new JobUpdate { State = outcome.State, Logs = lines, Result = outcome.Result, Error = outcome.Error }
                : new JobUpdate { State = JobState.Running, Logs = lines };
            if (!await client.UpdateAsync(id, update, _shutdown.Token))
            {
                logger.LogDebug("The controller no longer wants updates for job {JobId}.", id);
                return;
            }

            logs.Drop(lines.Count);
        }
        while (!delivered);
    }

    private void DeleteWorkspace(string path)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal); // git object files are read-only
            }

            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not delete workspace {Path}.", path);
        }
    }

    private sealed class RunningJob(Guid id)
    {
        public Guid Id { get; } = id;
        public Task? Task { get; set; }
        public volatile bool CancelRequested;
        public Action Cancel { get; set; } = () => { };
    }

    private sealed class LogBuffer
    {
        private readonly Lock _gate = new();
        private readonly List<string> _lines = [];

        public int Count
        {
            get
            {
                lock (_gate)
                {
                    return _lines.Count;
                }
            }
        }

        public void Add(string line)
        {
            lock (_gate)
            {
                _lines.Add(line);
            }
        }

        public List<string> Peek(int max)
        {
            lock (_gate)
            {
                return _lines.GetRange(0, Math.Min(max, _lines.Count));
            }
        }

        public void Drop(int count)
        {
            lock (_gate)
            {
                _lines.RemoveRange(0, Math.Min(count, _lines.Count));
            }
        }
    }
}
