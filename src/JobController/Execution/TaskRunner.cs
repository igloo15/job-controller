using System.Diagnostics;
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
/// Runs tasks: applies the overlap policy, a global concurrency limit, per-attempt timeout, retry with backoff, cancellation,
/// secrets and log capture, and records every run in the <see cref="InMemoryRunStore"/> and the <see cref="IRunHistoryStore"/>.
/// Never throws for a failing script; failures become run state. Registered as a hosted service so in-flight runs are
/// cancelled and awaited on shutdown.
/// </summary>
internal sealed partial class TaskRunner : IHostedService, IDisposable
{
    private sealed class ActiveRun(Guid runId, string taskId, RunLogBuffer log)
    {
        public Guid RunId { get; } = runId;
        public string TaskId { get; } = taskId;
        public RunLogBuffer Log { get; } = log;
        public CancellationTokenSource Cts { get; } = new();

        /// <summary>Completes as soon as the run is recorded and no longer counts as active: what overlap waiters (queue, replace) wait for.</summary>
        public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes after persistence and listeners too: what shutdown waits for, so the last runs are not lost.</summary>
        public TaskCompletionSource Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<Task> WaitFor { get; init; } = [];
        public bool Queued { get; set; }
    }

    private readonly Dictionary<ScriptLanguage, IScriptExecutor> _executors = [];
    private readonly SemaphoreSlim _slots;
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, ActiveRun> _active = [];
    private readonly JobControllerOptions _options;
    private readonly IReadOnlyList<IRunListener> _listeners;
    private readonly InMemoryRunStore _store;
    private readonly ISecretProvider _secrets;
    private readonly IRunHistoryStore _history;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<TaskRunner> _logger;
    private bool _stopping;

    public TaskRunner(
        IOptions<JobControllerOptions> options,
        IEnumerable<IScriptExecutor> executors,
        IEnumerable<IRunListener> listeners,
        InMemoryRunStore store,
        ISecretProvider secrets,
        IRunHistoryStore history,
        IServiceProvider services,
        TimeProvider time,
        ILogger<TaskRunner> logger)
    {
        _options = options.Value;
        _slots = new SemaphoreSlim(_options.MaxConcurrentRuns);
        _listeners = [.. listeners];
        _store = store;
        _secrets = secrets;
        _history = history;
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
    public StartOutcome TryStart(TaskEntry entry, RunTrigger trigger, out Guid runId)
    {
        var def = entry.Definition;
        ActiveRun active;
        lock (_gate)
        {
            runId = Guid.Empty;
            if (_stopping)
            {
                return StartOutcome.Stopping;
            }

            var running = _active.Values.Where(a => a.TaskId == def.Id).ToList();
            IReadOnlyList<Task> waitFor = [];
            var queued = false;

            if (running.Count > 0)
            {
                switch (def.Execution.Overlap)
                {
                    case OverlapPolicy.Skip:
                        LogSkipped(_logger, def.Id);
                        JobControllerTelemetry.Skipped.Add(1, new("task", def.Id), new("reason", "overlap"));
                        return StartOutcome.SkippedOverlap;

                    case OverlapPolicy.Queue:
                        if (running.Any(a => a.Queued))
                        {
                            LogSkipped(_logger, def.Id); // one waiting run is enough; further firings coalesce into it
                            JobControllerTelemetry.Skipped.Add(1, new("task", def.Id), new("reason", "overlap"));
                            return StartOutcome.SkippedOverlap;
                        }

                        waitFor = [.. running.Select(a => a.Released.Task)];
                        queued = true;
                        break;

                    case OverlapPolicy.Replace:
                        foreach (var other in running)
                        {
                            other.Cts.Cancel();
                        }

                        waitFor = [.. running.Select(a => a.Released.Task)];
                        break;

                    case OverlapPolicy.Allow:
                        break;
                }
            }

            runId = Guid.NewGuid();
            active = new ActiveRun(runId, def.Id, new RunLogBuffer(_options.History.MaxLogLinesPerRun, _time)) { WaitFor = waitFor, Queued = queued };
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
        JobControllerTelemetry.ActiveRuns.Add(1, new KeyValuePair<string, object?>("task", def.Id));

        _ = Task.Run(() => ExecuteAsync(active, entry, run));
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

    /// <summary>The log lines of a run that is still active, or <c>null</c> when it is not.</summary>
    public IReadOnlyList<RunLogEntry>? GetActiveLogs(Guid runId)
    {
        lock (_gate)
        {
            return _active.TryGetValue(runId, out var active) ? active.Log.Snapshot() : null;
        }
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

    private async Task ExecuteAsync(ActiveRun active, TaskEntry entry, TaskRun run)
    {
        var def = entry.Definition;
        var redactor = Redactor.None;
        var started = Stopwatch.GetTimestamp();
        using var activity = JobControllerTelemetry.Source.StartActivity("jobcontroller.run");
        activity?.SetTag("jobcontroller.task.id", def.Id);
        activity?.SetTag("jobcontroller.run.id", run.RunId.ToString());
        activity?.SetTag("jobcontroller.trigger", run.Trigger.ToString());
        using var scope = _logger.BeginScope(new Dictionary<string, object> { ["TaskId"] = def.Id, ["RunId"] = run.RunId });
        var token = active.Cts.Token;

        try
        {
            if (active.WaitFor.Count > 0)
            {
                try
                {
                    await Task.WhenAll(active.WaitFor).WaitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await FinishAsync(active, run with { Status = TaskRunStatus.Cancelled }, redactor, started, activity).ConfigureAwait(false);
                    return;
                }

                lock (_gate)
                {
                    active.Queued = false;
                }
            }

            var secrets = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var name in def.Secrets)
            {
                var value = _secrets.GetSecret(name);
                if (string.IsNullOrEmpty(value))
                {
                    var error = $"Secret '{name}' is not configured. Set JobController:Secrets:{name} (environment variable JobController__Secrets__{name}).";
                    active.Log.Write(LogLevel.Error, error);
                    await FinishAsync(active, run with { Status = TaskRunStatus.Failed, Error = error }, redactor, started, activity).ConfigureAwait(false);
                    return;
                }

                secrets[name] = value;
            }

            redactor = new Redactor(secrets.Values);
            await NotifyAsync(l => l.OnRunStartedAsync(run, token)).ConfigureAwait(false);

            var policy = def.Execution.Retry;
            var delay = policy.Delay;
            for (var attempt = 1; ; attempt++)
            {
                active.Log.Attempt = attempt;
                run = run with { Attempt = attempt, Status = TaskRunStatus.Pending };
                _store.Update(run);

                try
                {
                    await _slots.WaitAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await FinishAsync(active, run with { Status = TaskRunStatus.Cancelled }, redactor, started, activity).ConfigureAwait(false);
                    return;
                }

                (TaskRunStatus Status, string? Output, string? Error) outcome;
                try
                {
                    run = run with { Status = TaskRunStatus.Running };
                    _store.Update(run);
                    outcome = await AttemptAsync(active, entry, run, secrets, redactor).ConfigureAwait(false);
                }
                finally
                {
                    _slots.Release();
                }

                if (outcome.Status is TaskRunStatus.Succeeded or TaskRunStatus.Cancelled || attempt >= policy.MaxAttempts)
                {
                    await FinishAsync(active, run with { Status = outcome.Status, Output = outcome.Output, Error = outcome.Error }, redactor, started, activity)
                        .ConfigureAwait(false);
                    return;
                }

                LogRetry(_logger, attempt, policy.MaxAttempts, redactor.Apply(outcome.Error) ?? "");
                JobControllerTelemetry.Retries.Add(1, new KeyValuePair<string, object?>("task", def.Id));
                active.Log.Write(LogLevel.Warning, $"Attempt {attempt}/{policy.MaxAttempts} failed; retrying in {delay}.");
                run = run with { Error = redactor.Apply(outcome.Error) };
                _store.Update(run);
                try
                {
                    await Task.Delay(delay, _time, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    await FinishAsync(active, run with { Status = TaskRunStatus.Cancelled }, redactor, started, activity).ConfigureAwait(false);
                    return;
                }

                delay = Backoff(delay, policy.BackoffFactor);
            }
        }
        catch (Exception ex)
        {
            // Defensive: nothing above should throw, but a lost run record would leave the task "running" forever.
            LogUnexpected(_logger, ex);
            await FinishAsync(active, run with { Status = TaskRunStatus.Failed, Error = ex.Message }, redactor, started, activity).ConfigureAwait(false);
        }
    }

    private async Task<(TaskRunStatus, string?, string?)> AttemptAsync(
        ActiveRun active, TaskEntry entry, TaskRun run, Dictionary<string, string> secrets, Redactor redactor)
    {
        var def = entry.Definition;
        if (!_executors.TryGetValue(def.Script.Language, out var executor))
        {
            return (TaskRunStatus.Failed, null, $"No script executor is registered for language '{def.Script.Language}'.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(active.Cts.Token);
        timeout.CancelAfter(def.Execution.Timeout);
        using var warnCts = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        var warn = def.Execution.WarnAfter is { } threshold ? WarnAsync(run, threshold, warnCts.Token) : Task.CompletedTask;

        try
        {
            var context = new ScriptExecutionContext(
                def, Path.Combine(entry.Directory, def.Script.File), run.RunId, run.Attempt, run.Trigger, _services)
            {
                Secrets = secrets,
                LogSink = active.Log,
            };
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
            var error = $"{ex.GetType().Name}: {ex.Message}";
            active.Log.Write(LogLevel.Error, redactor.Apply(error) ?? error);
            return (TaskRunStatus.Failed, null, error);
        }
        finally
        {
            await warnCts.CancelAsync().ConfigureAwait(false);
            await warn.ConfigureAwait(false);
        }
    }

    private async Task WarnAsync(TaskRun run, TimeSpan threshold, CancellationToken ct)
    {
        try
        {
            await Task.Delay(threshold, _time, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // the attempt finished (or was stopped) first
        }

        LogSlow(_logger, run.TaskId, threshold);
        JobControllerTelemetry.SlowRuns.Add(1, new KeyValuePair<string, object?>("task", run.TaskId));
        await NotifyAsync(l => l.OnRunSlowAsync(run, threshold, CancellationToken.None)).ConfigureAwait(false);
    }

    private static IReadOnlyList<RunLogEntry> RedactLogs(IReadOnlyList<RunLogEntry> logs, Redactor redactor)
        => [.. logs.Select(l => l with { Message = redactor.Apply(l.Message) ?? "" })];

    private async Task FinishAsync(ActiveRun active, TaskRun run, Redactor redactor, long startedTimestamp, Activity? activity)
    {
        var done = run with
        {
            CompletedAt = _time.GetUtcNow(),
            Error = redactor.Apply(run.Error),
            Output = redactor.Apply(run.Output),
        };

        // Visible in history and no longer "active" at the same moment, so a caller that sees the run finish can start the next one.
        _store.Complete(done);
        lock (_gate)
        {
            _active.Remove(active.RunId);
        }

        JobControllerTelemetry.ActiveRuns.Add(-1, new KeyValuePair<string, object?>("task", done.TaskId));
        active.Released.TrySetResult();

        try
        {
            await _history.SaveRunAsync(done, RedactLogs(active.Log.Snapshot(), redactor), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogPersistFailed(_logger, done.RunId, ex); // history is best effort: never fail or hang a run over it
        }

        var tags = new KeyValuePair<string, object?>[]
        {
            new("task", done.TaskId), new("status", done.Status.ToString()), new("trigger", done.Trigger.ToString()),
        };
        JobControllerTelemetry.Runs.Add(1, tags);
        JobControllerTelemetry.RunDuration.Record(Stopwatch.GetElapsedTime(startedTimestamp).TotalSeconds, tags);
        activity?.SetTag("jobcontroller.status", done.Status.ToString());
        activity?.SetTag("jobcontroller.attempts", done.Attempt);
        if (done.Status is TaskRunStatus.Failed or TaskRunStatus.TimedOut)
        {
            activity?.SetStatus(ActivityStatusCode.Error, done.Error);
        }

        await NotifyAsync(l => l.OnRunCompletedAsync(done, CancellationToken.None)).ConfigureAwait(false);

        active.Cts.Dispose();
        active.Done.TrySetResult();
        LogFinished(_logger, done.Status, done.Attempt);
    }

    private async Task NotifyAsync(Func<IRunListener, Task> call)
    {
        foreach (var listener in _listeners)
        {
            try
            {
                await call(listener).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                LogListenerFailed(_logger, listener.GetType().Name, ex);
            }
        }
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Task '{TaskId}' has been running longer than {Threshold}")]
    private static partial void LogSlow(ILogger logger, string taskId, TimeSpan threshold);

    [LoggerMessage(Level = LogLevel.Information, Message = "Run finished: {Status} after {Attempts} attempt(s)")]
    private static partial void LogFinished(ILogger logger, TaskRunStatus status, int attempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error while running a task")]
    private static partial void LogUnexpected(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not save run {RunId} to the history store")]
    private static partial void LogPersistFailed(ILogger logger, Guid runId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Run listener {Listener} failed")]
    private static partial void LogListenerFailed(ILogger logger, string listener, Exception exception);
}
