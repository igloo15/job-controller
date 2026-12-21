using JobController.Abstractions;
using JobController.Models;
using JobController.Scheduling;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Quartz;

namespace JobController.Tests;

/// <summary>Runs the library inside a real generic host with the host's own Quartz scheduler.</summary>
public sealed class QuartzIntegrationTests
{
    public sealed class HostJob : IJob
    {
        public ValueTask Execute(IJobExecutionContext context, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    private sealed class FakeSource(string root) : ITaskRepositorySource
    {
        public Task<RepositorySnapshot> SyncAsync(CancellationToken cancellationToken)
            => Task.FromResult(new RepositorySnapshot(root, Guid.NewGuid().ToString("N"), true));
    }

    private sealed class FakeLoader : ITaskDefinitionLoader
    {
        public List<TaskDefinition> Tasks { get; } = [];

        public Task<TaskLoadResult> LoadAsync(RepositorySnapshot snapshot, CancellationToken cancellationToken)
        {
            // Tasks execute from snapshots of real folders, so give every fake task one.
            foreach (var def in Tasks)
            {
                var dir = Path.Combine(snapshot.RootPath, def.Path);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "main.py"), def.ContentHash ?? "");
            }

            return Task.FromResult(new TaskLoadResult([.. Tasks], new Dictionary<string, IReadOnlyList<string>>()));
        }
    }

    private static readonly TaskSchedule EverySecond = new() { Interval = TimeSpan.FromSeconds(1) };

    private static async Task<(IHost Host, FakeLoader Loader, FakeExecutor Executor)> StartAsync(bool withQuartz = true)
    {
        var temp = Path.Combine(Path.GetTempPath(), "jc-tests", Guid.NewGuid().ToString("N"));
        var loader = new FakeLoader();
        var executor = new FakeExecutor((_, _) => Task.FromResult(new ScriptResult("ran")));

        var builder = Host.CreateApplicationBuilder();
        if (withQuartz)
        {
            builder.Services.AddQuartz(q => q.AddJob<HostJob>(j => j.WithIdentity("host-job", "host").StoreDurably()));
            builder.Services.AddQuartzHostedService();
        }

        builder.Services.AddSingleton<ITaskRepositorySource>(new FakeSource(Path.Combine(temp, "repo")));
        builder.Services.AddSingleton<ITaskDefinitionLoader>(loader);
        builder.Services.AddJobController(o =>
        {
            o.Repository.Url = "https://example.com/tasks.git";
            o.SyncInterval = TimeSpan.Zero; // tests drive sync through RefreshAsync
            o.StatePath = Path.Combine(temp, "state");
        });
        builder.Services.AddSingleton<IScriptExecutor>(executor); // registered after the defaults, so it wins for Python

        var host = builder.Build();
        await host.StartAsync();
        return (host, loader, executor);
    }

    private static async Task<HashSet<string>> JobNames(IHost host)
    {
        var scheduler = await host.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        var keys = await scheduler.GetJobKeys(GroupMatcher<JobKey>.GroupEquals(TriggerFactory.Group));
        return [.. keys.Select(k => k.Name)];
    }

    [Fact]
    public async Task Tasks_AreScheduledOnTheHostScheduler_AndFire()
    {
        var (host, loader, executor) = await StartAsync();
        using var _ = host;
        var jobs = host.Services.GetRequiredService<IJobController>();
        loader.Tasks.Add(Tasks.Make("tick", schedule: EverySecond));

        await jobs.RefreshAsync();

        Assert.Equal(["tick"], await JobNames(host));
        var scheduler = await host.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        Assert.True(await scheduler.Exists(new JobKey("host-job", "host"))); // host's own job untouched

        await Tasks.WaitFor(() => jobs.GetHistory("tick").Count > 0, 10_000);
        var run = jobs.GetHistory("tick")[0];
        Assert.Equal(TaskRunStatus.Succeeded, run.Status);
        Assert.Equal(RunTrigger.Schedule, run.Trigger);
        Assert.Equal("ran", run.Output);
        Assert.True(executor.Calls >= 1);
        Assert.NotNull(jobs.GetStatus("tick")!.LastRun);
        Assert.NotNull(jobs.GetStatus("tick")!.NextFireTime);
        await host.StopAsync();
    }

    [Fact]
    public async Task RemovedAndDisabledTasks_AreUnscheduled_HostJobsSurvive()
    {
        var (host, loader, _) = await StartAsync();
        using var _ = host;
        var jobs = host.Services.GetRequiredService<IJobController>();
        var hourly = new TaskSchedule { Cron = "0 0 * * * ?" };
        loader.Tasks.AddRange([Tasks.Make("a", schedule: hourly), Tasks.Make("b", schedule: hourly), Tasks.Make("c", schedule: hourly)]);
        await jobs.RefreshAsync();
        Assert.Equal(["a", "b", "c"], (await JobNames(host)).Order());

        loader.Tasks.Clear();
        loader.Tasks.AddRange([Tasks.Make("a", schedule: hourly), Tasks.Make("b", enabled: false, schedule: hourly, hash: "h2")]);
        await jobs.RefreshAsync();

        Assert.Equal(["a"], await JobNames(host));
        Assert.Equal(TaskState.Disabled, jobs.GetStatus("b")!.State);
        Assert.Null(jobs.GetStatus("c"));
        var scheduler = await host.Services.GetRequiredService<ISchedulerFactory>().GetScheduler();
        Assert.True(await scheduler.Exists(new JobKey("host-job", "host")));
        await host.StopAsync();
    }

    [Fact]
    public async Task RunOnStartup_RunsOnceOnFirstLoad_AndManualTriggerWorks()
    {
        var (host, loader, _) = await StartAsync();
        using var _ = host;
        var jobs = host.Services.GetRequiredService<IJobController>();
        loader.Tasks.Add(Tasks.Make("boot", schedule: new TaskSchedule { Cron = "0 0 0 1 1 ? 2099", RunOnStartup = true }));

        await jobs.RefreshAsync();
        await Tasks.WaitFor(() => jobs.GetHistory("boot").Count == 1);
        Assert.Equal(RunTrigger.Startup, jobs.GetHistory("boot")[0].Trigger);

        await jobs.RefreshAsync(); // same task again: must not re-run
        await Task.Delay(200);
        Assert.Single(jobs.GetHistory("boot"));

        var runId = await jobs.TriggerAsync("boot");
        await Tasks.WaitFor(() => jobs.GetHistory("boot").Count == 2);
        Assert.Equal(runId, jobs.GetHistory("boot")[0].RunId);
        Assert.Equal(RunTrigger.Manual, jobs.GetHistory("boot")[0].Trigger);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => jobs.TriggerAsync("nope"));
        await host.StopAsync();
    }

    [Fact]
    public async Task WithoutQuartz_SyncFailsWithAClearMessage_AndIsReportedInSyncStatus()
    {
        var (host, loader, _) = await StartAsync(withQuartz: false);
        using var _ = host;
        var jobs = host.Services.GetRequiredService<IJobController>();
        loader.Tasks.Add(Tasks.Make("x"));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => jobs.RefreshAsync());

        Assert.Contains("AddQuartz", ex.Message);
        Assert.Contains("AddQuartz", jobs.GetSyncStatus().LastError);
        Assert.Null(jobs.GetSyncStatus().LastSuccess);
        await host.StopAsync();
    }

    [Fact]
    public async Task Soak_ManyFastTasks_FinishCleanly_WithNoLeakedActiveRuns()
    {
        var (host, loader, executor) = await StartAsync();
        using var _ = host;
        var jobs = host.Services.GetRequiredService<IJobController>();
        for (var i = 0; i < 40; i++)
        {
            loader.Tasks.Add(Tasks.Make($"soak-{i}", schedule: EverySecond));
        }

        await jobs.RefreshAsync();
        await Task.Delay(3500);
        await host.StopAsync();

        Assert.Empty(jobs.GetRunningTasks());
        Assert.True(executor.Calls >= 40, $"expected at least one firing per task, got {executor.Calls}");
        Assert.All(Enumerable.Range(0, 40), i => Assert.NotEmpty(jobs.GetHistory($"soak-{i}")));
        Assert.All(Enumerable.Range(0, 40).SelectMany(i => jobs.GetHistory($"soak-{i}")), r => Assert.Equal(TaskRunStatus.Succeeded, r.Status));
    }
}
