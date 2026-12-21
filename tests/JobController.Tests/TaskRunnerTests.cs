using JobController.Abstractions;
using JobController.Execution;
using JobController.History;
using JobController.Models;
using JobController.Options;
using JobController.Runs;
using JobController.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobController.Tests;

public sealed class TaskRunnerTests : IDisposable
{
    private readonly InMemoryRunStore _store;
    private readonly List<TaskRunner> _runners = [];
    private readonly JobControllerOptions _options = new() { MaxConcurrentRuns = 4 };

    public TaskRunnerTests() => _store = new InMemoryRunStore(Microsoft.Extensions.Options.Options.Create(_options));

    public void Dispose() => _runners.ForEach(r => r.Dispose());

    private readonly InMemoryRunHistoryStore _history = new();
    private readonly Dictionary<string, string> _secrets = [];
    private readonly List<IRunListener> _listeners = [];

    private sealed class DictionarySecrets(Dictionary<string, string> values) : ISecretProvider
    {
        public string? GetSecret(string name) => values.GetValueOrDefault(name);
    }

    private TaskRunner Create(params FakeExecutor[] executors)
    {
        var runner = new TaskRunner(
            Microsoft.Extensions.Options.Options.Create(_options), executors, _listeners, _store, new DictionarySecrets(_secrets), _history,
            new ServiceCollection().BuildServiceProvider(), TimeProvider.System, NullLogger<TaskRunner>.Instance);
        _runners.Add(runner);
        return runner;
    }

    private static StartOutcome Start(TaskRunner runner, TaskDefinition def, RunTrigger trigger, out Guid id)
        => runner.TryStart(Tasks.Entry(def), trigger, out id);

    private TaskRun Last(string id) => _store.GetHistory(id, 1)[0];

    private Task Finished(string id) => Tasks.WaitFor(() => _store.GetHistory(id, 1).Count > 0);

    private static FakeExecutor Succeeds(string? output = null)
        => new((_, _) => Task.FromResult(new ScriptResult(output)));

    private static FakeExecutor Blocks(out TaskCompletionSource release)
    {
        var tcs = release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return new FakeExecutor(async (_, ct) =>
        {
            await tcs.Task.WaitAsync(ct);
            return new ScriptResult();
        });
    }

    [Fact]
    public async Task Success_RecordsRunAndOutput()
    {
        var runner = Create(Succeeds("42"));

        Assert.Equal(StartOutcome.Started, Start(runner, Tasks.Make(), RunTrigger.Manual, out var id));
        await Finished("t");

        var run = Last("t");
        Assert.Equal(id, run.RunId);
        Assert.Equal(TaskRunStatus.Succeeded, run.Status);
        Assert.Equal("42", run.Output);
        Assert.Equal(RunTrigger.Manual, run.Trigger);
        Assert.Equal("rev", run.Revision);
        Assert.NotNull(run.CompletedAt);
        Assert.Empty(_store.GetActive());
    }

    [Fact]
    public async Task Failure_WithRetries_SucceedsOnLaterAttempt()
    {
        var executor = new FakeExecutor((ctx, _) => ctx.Attempt < 3
            ? throw new InvalidOperationException("boom")
            : Task.FromResult(new ScriptResult("ok")));
        var runner = Create(executor);
        var def = Tasks.Make(execution: new ExecutionSettings { Retry = new RetryPolicy { MaxAttempts = 3, Delay = TimeSpan.FromMilliseconds(10), BackoffFactor = 2 } });

        Start(runner, def, RunTrigger.Schedule, out _);
        await Finished("t");

        var run = Last("t");
        Assert.Equal(TaskRunStatus.Succeeded, run.Status);
        Assert.Equal(3, run.Attempt);
        Assert.Equal(3, executor.Calls);
    }

    [Fact]
    public async Task Failure_ExhaustsRetries()
    {
        var executor = new FakeExecutor((_, _) => throw new InvalidOperationException("boom"));
        var runner = Create(executor);
        var def = Tasks.Make(execution: new ExecutionSettings { Retry = new RetryPolicy { MaxAttempts = 2, Delay = TimeSpan.FromMilliseconds(5) } });

        Start(runner, def, RunTrigger.Schedule, out _);
        await Finished("t");

        var run = Last("t");
        Assert.Equal(TaskRunStatus.Failed, run.Status);
        Assert.Equal(2, executor.Calls);
        Assert.Contains("boom", run.Error);
    }

    [Fact]
    public async Task Timeout_MarksTimedOut()
    {
        var runner = Create(new FakeExecutor(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new ScriptResult();
        }));
        var def = Tasks.Make(execution: new ExecutionSettings { Timeout = TimeSpan.FromMilliseconds(50) });

        Start(runner, def, RunTrigger.Schedule, out _);
        await Finished("t");

        Assert.Equal(TaskRunStatus.TimedOut, Last("t").Status);
    }

    [Fact]
    public async Task ScriptThatExitsCleanlyWhenCancelled_IsNotReportedAsSucceeded()
    {
        var runner = Create(new FakeExecutor(async (_, ct) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException)
            {
                // cooperative script: swallows cancellation and returns normally
            }

            return new ScriptResult("partial");
        }));

        Start(runner, Tasks.Make("timeout", execution: new ExecutionSettings { Timeout = TimeSpan.FromMilliseconds(50) }), RunTrigger.Schedule, out _);
        Start(runner, Tasks.Make("cancel"), RunTrigger.Schedule, out var id);
        await Tasks.WaitFor(() => _store.GetActive("cancel")?.Status == TaskRunStatus.Running);
        runner.Cancel(id);
        await Finished("timeout");
        await Finished("cancel");

        Assert.Equal(TaskRunStatus.TimedOut, Last("timeout").Status);
        Assert.Equal(TaskRunStatus.Cancelled, Last("cancel").Status);
        Assert.Null(Last("cancel").Output);
    }

    [Fact]
    public async Task Cancel_MarksCancelled_AndDoesNotRetry()
    {
        var executor = Blocks(out _);
        var runner = Create(executor);
        var def = Tasks.Make(execution: new ExecutionSettings { Retry = new RetryPolicy { MaxAttempts = 5, Delay = TimeSpan.FromMilliseconds(5) } });
        Start(runner, def, RunTrigger.Manual, out var id);
        await Tasks.WaitFor(() => _store.GetActive("t")?.Status == TaskRunStatus.Running);

        Assert.True(runner.Cancel(id));
        await Finished("t");

        Assert.Equal(TaskRunStatus.Cancelled, Last("t").Status);
        Assert.Equal(1, executor.Calls);
        Assert.False(runner.Cancel(id)); // no longer active
    }

    [Fact]
    public async Task Overlap_IsSkippedUnlessAllowed()
    {
        var runner = Create(Blocks(out var release));

        Assert.Equal(StartOutcome.Started, Start(runner, Tasks.Make(), RunTrigger.Schedule, out _));
        Assert.Equal(StartOutcome.SkippedOverlap, Start(runner, Tasks.Make(), RunTrigger.Schedule, out _));

        var overlapping = Tasks.Make(execution: new ExecutionSettings { Overlap = OverlapPolicy.Allow });
        Assert.Equal(StartOutcome.Started, Start(runner, overlapping, RunTrigger.Schedule, out _));
        Assert.Equal(2, _store.GetActive().Count);

        release.SetResult();
        await Tasks.WaitFor(() => _store.GetActive().Count == 0);
    }

    [Fact]
    public async Task ConcurrencyLimit_QueuesExtraRunsAsPending()
    {
        _options.MaxConcurrentRuns = 1;
        var runner = Create(Blocks(out var release));

        Start(runner, Tasks.Make("a"), RunTrigger.Schedule, out _);
        await Tasks.WaitFor(() => _store.GetActive("a")?.Status == TaskRunStatus.Running);
        Start(runner, Tasks.Make("b"), RunTrigger.Schedule, out _);
        await Task.Delay(100);

        Assert.Equal(TaskRunStatus.Pending, _store.GetActive("b")!.Status);

        release.SetResult();
        await Finished("b");
        Assert.Equal(TaskRunStatus.Succeeded, Last("b").Status);
    }

    [Fact]
    public async Task MissingExecutor_FailsTheRun()
    {
        var runner = Create(new FakeExecutor((_, _) => Task.FromResult(new ScriptResult()), ScriptLanguage.Lua));

        Start(runner, Tasks.Make(), RunTrigger.Schedule, out _);
        await Finished("t");

        Assert.Equal(TaskRunStatus.Failed, Last("t").Status);
        Assert.Contains("No script executor", Last("t").Error);
    }

    [Fact]
    public async Task LaterExecutor_WinsForTheSameLanguage()
    {
        var first = Succeeds("first");
        var second = Succeeds("second");
        var runner = Create(first, second);

        Start(runner, Tasks.Make(), RunTrigger.Schedule, out _);
        await Finished("t");

        Assert.Equal("second", Last("t").Output);
    }

    [Fact]
    public async Task Stop_CancelsRunningAndRejectsNewRuns()
    {
        var runner = Create(Blocks(out _));
        Start(runner, Tasks.Make(), RunTrigger.Schedule, out _);
        await Tasks.WaitFor(() => _store.GetActive("t")?.Status == TaskRunStatus.Running);

        await runner.StopAsync(CancellationToken.None);

        Assert.Equal(TaskRunStatus.Cancelled, Last("t").Status);
        Assert.Equal(StartOutcome.Stopping, Start(runner, Tasks.Make("x"), RunTrigger.Schedule, out _));
    }
}
