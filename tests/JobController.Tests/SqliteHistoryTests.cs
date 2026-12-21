using JobController.History;
using JobController.Models;
using JobController.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobController.Tests;

public sealed class SqliteHistoryTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private SqliteRunHistoryStore Open()
        => new(Microsoft.Extensions.Options.Options.Create(new JobControllerOptions { StatePath = _dir.Path }), NullLogger<SqliteRunHistoryStore>.Instance);

    private static TaskRun Run(string task, TaskRunStatus status = TaskRunStatus.Succeeded, DateTimeOffset? at = null) => new()
    {
        RunId = Guid.NewGuid(),
        TaskId = task,
        Status = status,
        Trigger = RunTrigger.Schedule,
        StartedAt = at ?? DateTimeOffset.UtcNow,
        CompletedAt = (at ?? DateTimeOffset.UtcNow).AddSeconds(1),
        Output = "{\"a\":1}",
    };

    [Fact]
    public async Task RunsLogsAndPause_SurviveReopen()
    {
        var run = Run("a");
        using (var s = Open())
        {
            await s.InitializeAsync(default);
            await s.SaveRunAsync(run, [new RunLogEntry(DateTimeOffset.UtcNow, LogLevel.Warning, "hello", 1)], default);
            await s.SetPausedAsync("a", true, default);
            await s.SetPausedAsync("b", true, default);
            await s.SetPausedAsync("b", false, default);
        }

        using var again = Open();
        await again.InitializeAsync(default);
        var runs = await again.LoadRecentRunsAsync(10, default);
        Assert.Equal(run.RunId, Assert.Single(runs).RunId);
        Assert.Equal("{\"a\":1}", runs[0].Output);
        Assert.Equal("hello", Assert.Single(await again.GetRunLogsAsync(run.RunId, default)).Message);
        Assert.Equal(["a"], await again.LoadPausedTasksAsync(default));
    }

    [Fact]
    public async Task Purge_RemovesOldRuns_AndCapsPerTask()
    {
        using var s = Open();
        await s.InitializeAsync(default);
        var old = Run("a", at: DateTimeOffset.UtcNow.AddDays(-60));
        await s.SaveRunAsync(old, [], default);
        for (var i = 0; i < 5; i++)
        {
            await s.SaveRunAsync(Run("a", at: DateTimeOffset.UtcNow.AddMinutes(-i)), [], default);
        }

        await s.PurgeAsync(TimeSpan.FromDays(30), 3, default);

        var runs = await s.LoadRecentRunsAsync(100, default);
        Assert.Equal(3, runs.Count);
        Assert.DoesNotContain(runs, r => r.RunId == old.RunId);
    }

    [Fact]
    public async Task DatabaseWithLegacyTableNames_IsUpgradedInPlace_KeepingHistory()
    {
        var run = Run("a");
        using (var s = Open())
        {
            await s.InitializeAsync(default);
            await s.SaveRunAsync(run, [new RunLogEntry(DateTimeOffset.UtcNow, LogLevel.Information, "kept", 1)], default);
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var db = Path.Combine(_dir.Path, "jobcontroller.db");
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "ALTER TABLE JobController_Runs RENAME TO Runs; ALTER TABLE JobController_RunLogs RENAME TO RunLogs; ALTER TABLE JobController_PausedTasks RENAME TO PausedTasks;";
            cmd.ExecuteNonQuery();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var again = Open();
        await again.InitializeAsync(default);

        Assert.Equal(run.RunId, Assert.Single(await again.LoadRecentRunsAsync(10, default)).RunId);
        Assert.Equal("kept", Assert.Single(await again.GetRunLogsAsync(run.RunId, default)).Message);
        await again.SaveRunAsync(Run("b"), [], default); // writes work too
    }
}
