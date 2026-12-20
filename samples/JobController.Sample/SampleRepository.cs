using LibGit2Sharp;

namespace JobController.Sample;

/// <summary>
/// Convenience for <c>dotnet run</c>: when no repository URL is configured, build a local git repository from the example
/// tasks that ship with this sample, so the app is fully working with zero setup. Not part of the library.
/// </summary>
internal static class SampleRepository
{
    public static (string Path, string Branch) CreateFromExamples()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "example-tasks");
        if (!Directory.Exists(source))
        {
            throw new InvalidOperationException($"Example tasks were not found at '{source}'. Configure JobController:Repository:Url instead.");
        }

        var path = Path.Combine(Path.GetTempPath(), "jobcontroller-sample", "tasks-repo");
        if (Directory.Exists(path))
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal); // git object files are read-only
            }

            Directory.Delete(path, recursive: true);
        }

        Copy(source, Path.Combine(path, "tasks"));
        Repository.Init(path);
        using var repo = new Repository(path);
        Commands.Stage(repo, "*");
        var author = new Signature("sample", "sample@example.com", DateTimeOffset.UtcNow);
        repo.Commit("Example tasks", author, author);
        return (path, repo.Head.FriendlyName);
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var dir in Directory.GetDirectories(from))
        {
            Copy(dir, Path.Combine(to, Path.GetFileName(dir)));
        }
    }
}
