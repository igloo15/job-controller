using JobController.Validation;

namespace JobController.Tests;

public sealed class ValidatorTests : IDisposable
{
    private readonly TempDirectory _dir = new();

    public void Dispose() => _dir.Dispose();

    private static string Examples()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "JobController.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, "docs", "examples");
    }

    [Fact]
    public async Task ExampleRepository_IsValid()
    {
        var report = await TaskRepositoryValidator.ValidateAsync(Examples(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(report.IsValid, string.Join("; ", report.Errors.SelectMany(e => e.Value)));
        Assert.Equal(6, report.Tasks.Count);
    }

    [Fact]
    public async Task BrokenTask_IsReportedByFolder_WhileOthersLoad()
    {
        _dir.Write("tasks/good/task.yaml", "schemaVersion: 1\nname: Good\nschedule:\n  cron: \"0 0 * * * ?\"\nscript:\n  language: python\n  file: main.py\n");
        _dir.Write("tasks/good/main.py", "print('x')");
        _dir.Write("tasks/bad/task.yaml", "schemaVersion: 1\nname: Bad\nschedule:\n  cron: \"nonsense\"\nscript:\n  language: python\n  file: missing.py\n");

        var report = await TaskRepositoryValidator.ValidateAsync(_dir.Path, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(report.IsValid);
        Assert.Contains("bad", report.Errors.Keys);
        Assert.Equal("good", Assert.Single(report.Tasks).Id);
    }

    [Fact]
    public async Task MissingTasksFolder_IsReported()
    {
        var report = await TaskRepositoryValidator.ValidateAsync(_dir.Path, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(report.IsValid);
    }
}
