using JobController.Abstractions;
using JobController.Definitions;
using JobController.Models;
using JobController.Options;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobController.Tests;

public sealed class YamlTaskDefinitionLoaderTests : IDisposable
{
    private const string ValidYaml = """
        schemaVersion: 1
        name: Sample
        schedule:
          cron: "0 0 2 * * ?"
        script:
          language: python
          file: main.py
        """;

    private readonly TempDirectory _repo = new();

    public void Dispose() => _repo.Dispose();

    private static YamlTaskDefinitionLoader CreateLoader(string tasksPath = "tasks")
        => new(Microsoft.Extensions.Options.Options.Create(new JobControllerOptions { TasksPath = tasksPath }),
            NullLogger<YamlTaskDefinitionLoader>.Instance);

    private static Task<TaskLoadResult> LoadAsync(string root, string tasksPath = "tasks")
        => CreateLoader(tasksPath).LoadAsync(new RepositorySnapshot(root, "abc123", true), CancellationToken.None);

    private void AddTask(string folder, string yaml = ValidYaml, string scriptName = "main.py", string script = "def main(ctx): pass")
    {
        _repo.Write($"tasks/{folder}/task.yaml", yaml);
        if (scriptName.Length > 0)
        {
            _repo.Write($"tasks/{folder}/{scriptName}", script);
        }
    }

    [Fact]
    public async Task ShippedExamples_AreAllValid()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "JobController.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var result = await LoadAsync(Path.Combine(dir.FullName, "docs", "examples"));

        Assert.Empty(result.Errors);
        Assert.Equal(["cache-warmer", "heartbeat", "nightly-cleanup", "report-builder", "secret-demo", "sync-prices"], result.Tasks.Select(t => t.Id).Order());
        Assert.Equal(
            [ScriptLanguage.CSharp, ScriptLanguage.Python, ScriptLanguage.Python, ScriptLanguage.Lua, ScriptLanguage.JavaScript, ScriptLanguage.TypeScript],
            result.Tasks.Select(t => t.Script.Language).Order());
    }

    [Fact]
    public async Task ValidTask_MapsAllFields()
    {
        AddTask("full", """
            schemaVersion: 1
            id: custom-id
            name: Full
            description: d
            enabled: false
            tags: [a, b]
            schedule:
              interval: PT15M
              runOnStartup: true
              startAt: 2030-01-01T00:00:00Z
            script:
              language: python
              file: main.py
            execution:
              timeout: PT10M
              overlap: queue
              retry:
                maxAttempts: 3
                delay: PT5S
                backoffFactor: 2
            parameters:
              days: 30
              ratio: 1.5
              flag: true
              text: "30"
              nested: { list: [1, two] }
            """);

        var result = await LoadAsync(_repo.Path);

        Assert.Empty(result.Errors);
        var t = Assert.Single(result.Tasks);
        Assert.Equal("custom-id", t.Id);
        Assert.False(t.Enabled);
        Assert.Equal(["a", "b"], t.Tags);
        Assert.Equal(TimeSpan.FromMinutes(15), t.Schedule.Interval);
        Assert.True(t.Schedule.RunOnStartup);
        Assert.Equal(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero), t.Schedule.StartAt);
        Assert.Equal(TimeSpan.FromMinutes(10), t.Execution.Timeout);
        Assert.Equal(OverlapPolicy.Queue, t.Execution.Overlap);
        Assert.Equal(3, t.Execution.Retry.MaxAttempts);
        Assert.Equal(TimeSpan.FromSeconds(5), t.Execution.Retry.Delay);
        Assert.Equal(2.0, t.Execution.Retry.BackoffFactor);
        Assert.Equal("tasks/full", t.Path);
        Assert.Equal("abc123", t.Revision);
        Assert.Equal(30L, t.Parameters["days"]);
        Assert.Equal(1.5, t.Parameters["ratio"]);
        Assert.Equal(true, t.Parameters["flag"]);
        Assert.Equal("30", t.Parameters["text"]); // quoted stays a string
        var nested = Assert.IsType<Dictionary<string, object?>>(t.Parameters["nested"]);
        Assert.Equal([1L, "two"], Assert.IsType<List<object?>>(nested["list"]));
    }

    [Fact]
    public async Task Defaults_AreApplied_AndIdComesFromFolder()
    {
        AddTask("my-task");

        var t = Assert.Single((await LoadAsync(_repo.Path)).Tasks);

        Assert.Equal("my-task", t.Id);
        Assert.True(t.Enabled);
        Assert.Equal("UTC", t.Schedule.TimeZone);
        Assert.Equal(TimeSpan.FromMinutes(5), t.Execution.Timeout);
        Assert.Equal(1, t.Execution.Retry.MaxAttempts);
        Assert.Equal(OverlapPolicy.Skip, t.Execution.Overlap);
    }

    [Theory]
    [InlineData("not-yaml: [", "not valid YAML")]
    [InlineData("name: x", "schemaVersion")]
    [InlineData("- a\n- b", "mapping")]
    public async Task BadDocument_IsReportedAndIsolated(string yaml, string expected)
    {
        AddTask("good");
        AddTask("bad", yaml);

        var result = await LoadAsync(_repo.Path);

        Assert.Equal("good", Assert.Single(result.Tasks).Id);
        Assert.Contains(result.Errors["bad"], e => e.Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("cron: \"not a cron\"", "cron")]
    [InlineData("cron: \"0 0 2 * * ?\"\n  timeZone: Mars/Olympus", "timeZone")]
    [InlineData("interval: PT0S", "PT1S")]
    [InlineData("cron: \"0 0 2 * * ?\"\n  startAt: 2031-01-01T00:00:00Z\n  endAt: 2030-01-01T00:00:00Z", "before")]
    [InlineData("cron: \"0 0 2 * * ?\"\n  interval: PT5M", "")]
    public async Task BadSchedule_IsRejected(string schedule, string expected)
    {
        AddTask("t", $"""
            schemaVersion: 1
            name: T
            schedule:
              {schedule}
            script:
              language: python
              file: main.py
            """);

        var result = await LoadAsync(_repo.Path);

        Assert.Empty(result.Tasks);
        Assert.Contains(result.Errors["t"], e => e.Contains(expected, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ScriptProblems_AreRejected()
    {
        AddTask("missing-script", scriptName: "");
        AddTask("wrong-ext", ValidYaml.Replace("main.py", "main.lua"), scriptName: "main.lua");
        AddTask("escapes", ValidYaml.Replace("main.py", "../outside.py"));

        var result = await LoadAsync(_repo.Path);

        Assert.Empty(result.Tasks);
        Assert.Contains("does not exist", string.Join(' ', result.Errors["missing-script"]));
        Assert.Contains("extension", string.Join(' ', result.Errors["wrong-ext"]));
        Assert.NotEmpty(result.Errors["escapes"]);
    }

    [Fact]
    public async Task MissingTaskYaml_Duplicates_AndIgnoredFolders()
    {
        Directory.CreateDirectory(_repo.Combine("tasks", "empty"));
        AddTask("a", ValidYaml.Replace("name: Sample", "id: same\nname: Sample"));
        AddTask("b", ValidYaml.Replace("name: Sample", "id: same\nname: Sample"));
        AddTask("_shared");
        AddTask(".hidden");
        AddTask("Bad_Folder_Name"); // uppercase folder is not a valid id

        var result = await LoadAsync(_repo.Path);

        Assert.Equal("same", Assert.Single(result.Tasks).Id);
        Assert.Contains("Missing", result.Errors["empty"][0]);
        Assert.Contains("Duplicate", result.Errors["b"][0]);
        Assert.Contains("id", result.Errors["Bad_Folder_Name"][0]);
        Assert.DoesNotContain("_shared", result.Errors.Keys);
        Assert.DoesNotContain(".hidden", result.Errors.Keys);
    }

    [Fact]
    public async Task MissingTasksFolder_ReportsRepositoryError()
    {
        var result = await LoadAsync(_repo.Path);

        Assert.Empty(result.Tasks);
        Assert.Single(result.Errors["(repository)"]);
    }

    [Fact]
    public async Task ContentHash_ChangesWithScript_NotWithOtherTasks()
    {
        AddTask("a");
        AddTask("b");
        var first = (await LoadAsync(_repo.Path)).Tasks.ToDictionary(t => t.Id);

        _repo.Write("tasks/a/main.py", "def main(ctx): return 1");
        var second = (await LoadAsync(_repo.Path)).Tasks.ToDictionary(t => t.Id);

        Assert.NotEqual(first["a"].ContentHash, second["a"].ContentHash);
        Assert.Equal(first["b"].ContentHash, second["b"].ContentHash);
    }
}
