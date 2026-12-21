using JobController.Abstractions;
using JobController.Models;
using LibGit2Sharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Quartz;

namespace JobController.Tests;

/// <summary>
/// The whole product, no fakes: a real git repository built from <c>docs/examples</c>, loaded through LibGit2Sharp and the YAML
/// loader, scheduled on a real Quartz host, and executed by the real C#, Python, Lua, JavaScript and TypeScript executors.
/// </summary>
public sealed class EndToEndTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string ExamplesTasks()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "JobController.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, "docs", "examples", "tasks");
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        foreach (var sub in Directory.GetDirectories(from))
        {
            CopyDirectory(sub, Path.Combine(to, Path.GetFileName(sub)));
        }
    }

    [Fact]
    public async Task ExampleRepository_RunsEveryLanguage()
    {
        Assert.SkipUnless(ScriptHarness.Available("python3") && ScriptHarness.Available("node"), "python3 and node are required");

        var origin = _temp.Combine("origin");
        CopyDirectory(ExamplesTasks(), Path.Combine(origin, "tasks"));
        Repository.Init(origin);
        string branch;
        using (var repo = new Repository(origin))
        {
            Commands.Stage(repo, "*");
            var sig = new Signature("t", "t@example.com", DateTimeOffset.UtcNow);
            repo.Commit("examples", sig, sig);
            branch = repo.Head.FriendlyName;
        }

        var builder = Host.CreateApplicationBuilder();
        builder.Configuration["JobController:Secrets:DEMO_TOKEN"] = "abc12345-secret";
        builder.Services.AddQuartz();
        builder.Services.AddQuartzHostedService();
        builder.Services.AddJobController(o =>
        {
            o.Repository.Url = origin;
            o.Repository.Branch = branch;
            o.LocalPath = _temp.Combine("clone");
            o.StatePath = _temp.Combine("state");
            o.SyncInterval = TimeSpan.Zero;
        });
        using var host = builder.Build();
        await host.StartAsync();
        var jobs = host.Services.GetRequiredService<IJobController>();

        await jobs.RefreshAsync();

        Assert.Equal(["cache-warmer", "heartbeat", "nightly-cleanup", "report-builder", "secret-demo", "sync-prices"], jobs.GetTasks().Select(t => t.Id));
        Assert.All(jobs.GetStatuses(), s => Assert.Empty(s.ValidationErrors));

        // sync-prices has runOnStartup, so it is already running; let it finish before triggering anything.
        await Tasks.WaitFor(() => jobs.GetHistory("sync-prices").Count == 1 && jobs.GetHistory("secret-demo").Count == 1, 20_000);
        foreach (var id in new[] { "nightly-cleanup", "heartbeat", "report-builder", "cache-warmer" })
        {
            await jobs.TriggerAsync(id);
        }

        foreach (var id in new[] { "nightly-cleanup", "heartbeat", "report-builder", "cache-warmer", "sync-prices", "secret-demo" })
        {
            await Tasks.WaitFor(() => jobs.GetHistory(id).Any(r => r.Status == TaskRunStatus.Succeeded || r.Status == TaskRunStatus.Failed), 20_000);
            var run = jobs.GetHistory(id).First(r => r.Status is TaskRunStatus.Succeeded or TaskRunStatus.Failed);
            Assert.True(run.Status == TaskRunStatus.Succeeded, $"{id}: {run.Status} {run.Error}");
        }

        Assert.Equal("""{"removed":0}""", jobs.GetHistory("nightly-cleanup")[0].Output);
        Assert.Equal("""{"synced":0}""", jobs.GetHistory("sync-prices")[0].Output);
        Assert.Equal("""{"built":true}""", jobs.GetHistory("report-builder")[0].Output);
        Assert.Equal("""{"warmed":["eu","us","apac"]}""", jobs.GetHistory("cache-warmer")[0].Output);
        Assert.Equal(RunTrigger.Startup, jobs.GetHistory("sync-prices")[0].Trigger);

        // The secret reached the script (its length is reported) but never appears in the logs.
        Assert.Equal("""{"tokenLength":15}""", jobs.GetHistory("secret-demo")[0].Output);
        var secretLogs = await jobs.GetRunLogsAsync(jobs.GetHistory("secret-demo")[0].RunId);
        Assert.NotEmpty(secretLogs);
        Assert.DoesNotContain(secretLogs, l => l.Message.Contains("abc12345", StringComparison.Ordinal));
        Assert.Contains("ok", jobs.GetHistory("heartbeat")[0].Output!.Replace("\"", ""));

        await host.StopAsync();
    }
}
