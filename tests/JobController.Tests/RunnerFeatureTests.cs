using JobController.Abstractions;
using JobController.Execution;
using JobController.History;
using JobController.Models;
using JobController.Options;
using JobController.Runs;
using JobController.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobController.Tests;

public sealed class RunnerFeatureTests : IDisposable
{
    private readonly JobControllerOptions _options = new() { MaxConcurrentRuns = 4 };
    private readonly InMemoryRunStore _store;
    private readonly InMemoryRunHistoryStore _history = new();
    private readonly Dictionary<string, string> _secrets = [];
    private readonly List<IRunListener> _listeners = [];
    private readonly List<TaskRunner> _runners = [];

    public RunnerFeatureTests() => _store = new InMemoryRunStore(Microsoft.Extensions.Options.Options.Create(_options));

    public void Dispose() => _runners.ForEach(r => r.Dispose());

    private sealed class DictionarySecrets(Dictionary<string, string> values) : ISecretProvider
    {
        public string? GetSecret(string name) => values.GetValueOrDefault(name);
    }

    private sealed class RecordingListener : IRunListener
    {
        public List<string> Events { get; } = [];

        public Task OnRunStartedAsync(TaskRun run, CancellationToken ct) { lock (Events) { Events.Add("started"); } return Task.CompletedTask; }

        public Task OnRunCompletedAsync(TaskRun run, CancellationToken ct) { lock (Events) { Events.Add("completed:" + run.Status); } return Task.CompletedTask; }

        public Task OnRunSlowAsync(TaskRun run, TimeSpan threshold, CancellationToken ct) { lock (Events) { Events.Add("slow"); } return Task.CompletedTask; }
    }

    private TaskRunner Create(FakeExecutor executor)
    {
        var runner = new TaskRunner(
            Microsoft.Extensions.Options.Options.Create(_options), [executor], _listeners, _store, new DictionarySecrets(_secrets), _history,
            new ServiceCollection().BuildServiceProvider(), TimeProvider.System, NullLogger<TaskRunner>.Instance);
        _runners.Add(runner);
        return runner;
    }

    private Task Finished(string id, int count = 1) => Tasks.WaitFor(() => _store.GetHistory(id, 10).Count >= count);

    private static TaskDefinition WithOverlap(OverlapPolicy policy, string[]? secrets = null, TimeSpan? warn = null)
        => Tasks.Make(execution: new ExecutionSettings { Overlap = policy, WarnAfter = warn, Timeout = TimeSpan.FromSeconds(30) }) with { Secrets = secrets ?? [] };

    [Fact]
    public async Task Secrets_AreDelivered_AndRedactedFromLogsOutputAndError()
    {
        _secrets["TOKEN"] = "s3cr3t-value";
        string? seen = null;
        var runner = Create(new FakeExecutor((ctx, _) =>
        {
            seen = ctx.Secrets["TOKEN"];
            ctx.LogSink!.Write(LogLevel.Information, $"using {seen}");
            return Task.FromResult(new ScriptResult($"\"{seen}\""));
        }));

        runner.TryStart(Tasks.Entry(WithOverlap(OverlapPolicy.Skip, ["TOKEN"])), RunTrigger.Manual, out var id);
        await Finished("t");

        Assert.Equal("s3cr3t-value", seen);
        var run = _store.GetHistory("t", 1)[0];
        Assert.DoesNotContain("s3cr3t", run.Output);
        var logs = await _history.GetRunLogsAsync(id, default);
        Assert.Contains(logs, l => l.Message == "using ***");
        Assert.DoesNotContain(logs, l => l.Message.Contains("s3cr3t", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MissingSecret_FailsTheRunWithoutExecuting()
    {
        var executor = new FakeExecutor((_, _) => Task.FromResult(new ScriptResult()));
        var runner = Create(executor);

        runner.TryStart(Tasks.Entry(WithOverlap(OverlapPolicy.Skip, ["NOPE"])), RunTrigger.Manual, out _);
        await Finished("t");

        var run = _store.GetHistory("t", 1)[0];
        Assert.Equal(TaskRunStatus.Failed, run.Status);
        Assert.Contains("NOPE", run.Error);
        Assert.Equal(0, executor.Calls);
    }

    [Fact]
    public async Task Queue_RunsOneWaiter_AfterActiveRun_AndCoalescesFurtherFirings()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = Create(new FakeExecutor(async (_, ct) => { await release.Task.WaitAsync(ct); return new ScriptResult(); }));
        var def = WithOverlap(OverlapPolicy.Queue);

        Assert.Equal(StartOutcome.Started, runner.TryStart(Tasks.Entry(def), RunTrigger.Schedule, out _));
        Assert.Equal(StartOutcome.Started, runner.TryStart(Tasks.Entry(def), RunTrigger.Schedule, out _));
        Assert.Equal(StartOutcome.SkippedOverlap, runner.TryStart(Tasks.Entry(def), RunTrigger.Schedule, out _));

        release.SetResult();
        await Finished("t", 2);
        Assert.All(_store.GetHistory("t", 10), r => Assert.Equal(TaskRunStatus.Succeeded, r.Status));
    }

    [Fact]
    public async Task Replace_CancelsActiveRun_AndStartsNew()
    {
        var calls = 0;
        var runner = Create(new FakeExecutor(async (_, ct) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return new ScriptResult("\"second\"");
        }));
        var def = WithOverlap(OverlapPolicy.Replace);

        runner.TryStart(Tasks.Entry(def), RunTrigger.Schedule, out var first);
        await Tasks.WaitFor(() => calls == 1);
        Assert.Equal(StartOutcome.Started, runner.TryStart(Tasks.Entry(def), RunTrigger.Schedule, out _));
        await Finished("t", 2);

        var runs = _store.GetHistory("t", 10);
        Assert.Contains(runs, r => r.RunId == first && r.Status == TaskRunStatus.Cancelled);
        Assert.Contains(runs, r => r.Status == TaskRunStatus.Succeeded);
    }

    [Fact]
    public async Task WarnAfter_RaisesSlowEvent_AndListenersSeeLifecycle()
    {
        var listener = new RecordingListener();
        _listeners.Add(listener);
        var runner = Create(new FakeExecutor(async (_, ct) => { await Task.Delay(400, ct); return new ScriptResult(); }));

        runner.TryStart(Tasks.Entry(WithOverlap(OverlapPolicy.Skip, warn: TimeSpan.FromMilliseconds(50))), RunTrigger.Manual, out _);
        await Finished("t");
        await Tasks.WaitFor(() => { lock (listener.Events) { return listener.Events.Contains("completed:Succeeded"); } });

        lock (listener.Events)
        {
            Assert.Equal(["started", "slow", "completed:Succeeded"], listener.Events);
        }
    }

    [Fact]
    public async Task LogBuffer_KeepsMostRecentLines_WithDroppedMarker()
    {
        _options.History.MaxLogLinesPerRun = 5;
        var runner = Create(new FakeExecutor((ctx, _) =>
        {
            for (var i = 0; i < 20; i++)
            {
                ctx.LogSink!.Write(LogLevel.Information, $"line {i}");
            }

            return Task.FromResult(new ScriptResult());
        }));

        runner.TryStart(Tasks.Entry(WithOverlap(OverlapPolicy.Skip)), RunTrigger.Manual, out var id);
        await Finished("t");
        await Task.Delay(100);

        var logs = await _history.GetRunLogsAsync(id, default);
        Assert.Contains(logs, l => l.Message == "line 19");
        Assert.DoesNotContain(logs, l => l.Message == "line 0");
        Assert.Contains(logs, l => l.Message.Contains("dropped", StringComparison.OrdinalIgnoreCase));
    }
}
