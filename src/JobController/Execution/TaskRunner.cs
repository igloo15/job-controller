using JobController.Abstractions;
using JobController.Models;
using JobController.Options;
using JobController.Runs;
using JobController.Scheduling;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.Execution;

internal enum StartOutcome
{
    Started,
    SkippedOverlap,
    Stopping,
}

/// <summary>
/// Runs tasks: applies the overlap rule, a global concurrency limit, per-run timeout, retry with backoff and cancellation,
/// and records every run in the <see cref="InMemoryRunStore"/>. Never throws for a failing script; failures become run state.
/// Registered as a hosted service so in-flight runs are cancelled and awaited on shutdown.
/// </summary>
internal sealed partial class TaskRunner : IHostedService, IDisposable
{
    private sealed class ActiveRun(Guid runId, string taskId)
    {
        public Guid RunId { get; } = runId;
        public string TaskId { get; } = taskId;
        public CancellationTokenSource Cts { get; } = new();
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Dictionary<ScriptLanguage, IScriptExecutor> _executors = [];
    private readonly SemaphoreSlim _slots;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, ActiveRun> _active = [];
    private readonly InMemoryRunStore _store;
    private readonly TaskRegistry _registry;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<TaskRunner> _logger;
    private bool _stopping;

    public TaskRunner(
        IOptions<JobControllerOptions> options,
        IEnumerable<IScriptExecutor> executors,
        InMemoryRunStore store,
        TaskRegistry registry,
        IServiceProvider services,
        TimeProvider time,
        ILogger<TaskRunner> logger)
    {
        _slots = new SemaphoreSlim(options.Value.MaxConcurrentRuns);
        _store = store;
        _registry = registry;
        _services = services;
        _time = time;
        _logger = logger;

        // Registration order matters: a later executor replaces an earlier one for the same language.
        foreach (var executor in executors)
        {
            foreach (var language in executor.Languages)
            {
                _executors[language] = executor;
            }
        }
    }

    /// <summary>Registers a run and starts it in the background. Returns immediately.</summary>
    public StartOutcome TryStart(TaskDefinition def, RunTrigger trigger, out Guid runId)
    {
        ActiveRun active;
        lock (_gate)
        {
            runId = Guid.Empty;
            if (_stopping)
            {
                return StartOutcome.Stopping;
            }

            if (!def.Execution.AllowOverlap && _active.Values.Any(a => a.TaskId == def.Id))
            {
                LogSkipped(_logger, def.Id);
                return StartOutcome.SkippedOverlap;
            }

            runId = Guid.NewGuid();
            active = new ActiveRun(runId, def.Id);
            _active[runId] = active;
        }

        var run = new TaskRun
        {
            RunId = runId,
            TaskId = def.Id,
            Status = TaskRunStatus.Pending,
            Trigger = trigger,
            StartedAt = _time.GetUtcNow(),
            Revision = def.Revision,
        };
        _store.Start(run);

        _ = Task.Run(() => ExecuteAsync(active, def, run));
        return StartOutcome.Started;
    }

    public bool Cancel(Guid runId)
    {
        ActiveRun? active;
        lock (_gate)
        {
            _active.TryGetValue(runId, out active);
        }

        if (active is null)
        {
            return false;
        }

        active.Cts.Cancel();
        return true;
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        List<ActiveRun> running;
        lock (_gate)
        {
            _stopping = true;
            running = [.. _active.Values];
        }

        foreach (var a in running)
        {
            a.Cts.Cancel();
        }

        try
        {
            // Wait for the runs to unwind, but give up when the host's shutdown timeout expires.
            await Task.WhenAll(running.Select(a => a.Done.Task)).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose() => _slots.Dispose();

    private async Task ExecuteAsync(ActiveRun active, TaskDefinition def, TaskRun run)
    {
        using var scope = _logger.BeginScope(new Dictionary<string, object> { ["TaskId"] = def.Id, ["RunId"] = run.RunId });
        var policy = def.Execution.Retry;
        var delay = policy.Delay;
        var token = active.Cts.Token;

        try
        {
            for (var attempt = 1; ; attempt++)
            {
                run = run with { Attempt = attempt, Status = TaskRunStatus.Pending };
                _store.Update(run);

                try
                {
                    await _slots.WaitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Finish(active, run with { Status = TaskRunStatus.Cancelled });
                    return;
                }

                (TaskRunStatus Status, string? Output, string? Error) outcome;
                try
                {
                    run = run with { Status = TaskRunStatus.Running };
                    _store.Update(run);
                    outcome = await AttemptAsync(active, def, run).ConfigureAwait(false);
                }
                finally
                {
                    _slots.Release();
                }

                if (outcome.Status is TaskRunStatus.Succeeded or TaskRunStatus.Cancelled || attempt >= policy.MaxAttempts)
                {
                    Finish(active, run with { Status = outcome.Status, Output = outcome.Output, Error = outcome.Error });
                    return;
                }

                LogRetry(_logger, attempt, policy.MaxAttempts, outcome.Error ?? "");
                run = run with { Error = outcome.Error };
                _store.Update(run);
                try
                {
                    await Task.Delay(delay, _time, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Finish(active, run with { Status = TaskRunStatus.Cancelled });
                    return;
                }

                delay = Backoff(delay, policy.BackoffFactor);
            }
        }
        catch (Exception ex)
        {
            // Defensive: nothing above should throw, but a lost run record would leave the task "running" forever.
            LogUnexpected(_logger, ex);
            Finish(active, run with { Status = TaskRunStatus.Failed, Error = ex.Message });
        }
    }

    private async Task<(TaskRunStatus, string?, string?)> AttemptAsync(ActiveRun active, TaskDefinition def, TaskRun run)
    {
        if (!_executors.TryGetValue(def.Script.Language, out var executor))
        {
            return (TaskRunStatus.Failed, null, $"No script executor is registered for language '{def.Script.Language}'.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(active.Cts.Token);
        timeout.CancelAfter(def.Execution.Timeout);

        try
        {
            var path = Path.Combine(_registry.RootPath, def.Path, def.Script.File);
            var context = new ScriptExecutionContext(def, path, run.RunId, run.Attempt, run.Trigger, _services);
            var result = await executor.ExecuteAsync(context, timeout.Token).ConfigureAwait(false);

            // A script that noticed the cancellation and returned normally was asked to stop: its result is not a success.
            timeout.Token.ThrowIfCancellationRequested();
            return (TaskRunStatus.Succeeded, result.Output, null);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            return active.Cts.IsCancellationRequested
                ? (TaskRunStatus.Cancelled, null, null)
                : (TaskRunStatus.TimedOut, null, $"Timed out after {def.Execution.Timeout}.");
        }
        catch (Exception ex)
        {
            return (TaskRunStatus.Failed, null, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private void Finish(ActiveRun active, TaskRun run)
    {
        var done = run with { CompletedAt = _time.GetUtcNow() };
        _store.Complete(done);
        lock (_gate)
        {
            _active.Remove(active.RunId);
        }

        active.Cts.Dispose();
        active.Done.TrySetResult();
        LogFinished(_logger, done.Status, done.Attempt);
    }

    private static TimeSpan Backoff(TimeSpan delay, double factor)
    {
        var next = delay.Ticks * factor;
        return TimeSpan.FromTicks((long)Math.Min(next, TimeSpan.FromDays(1).Ticks));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Skipped a firing of '{TaskId}': the previous run is still active")]
    private static partial void LogSkipped(ILogger logger, string taskId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Attempt {Attempt}/{Max} failed: {Error}. Retrying")]
    private static partial void LogRetry(ILogger logger, int attempt, int max, string error);

    [LoggerMessage(Level = LogLevel.Information, Message = "Run finished: {Status} after {Attempts} attempt(s)")]
    private static partial void LogFinished(ILogger logger, TaskRunStatus status, int attempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error while running a task")]
    private static partial void LogUnexpected(ILogger logger, Exception exception);
}
