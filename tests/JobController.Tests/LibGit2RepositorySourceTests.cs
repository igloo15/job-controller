using JobController.Git;
using JobController.Options;
using LibGit2Sharp;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobController.Tests;

public sealed class LibGit2RepositorySourceTests : IDisposable
{
    private static readonly Signature Author = new("t", "t@example.com", DateTimeOffset.UtcNow);

    private readonly TempDirectory _temp = new();
    private readonly string _origin;

    public LibGit2RepositorySourceTests()
    {
        _origin = _temp.Combine("origin");
        Repository.Init(_origin);
        Commit("tasks/a/task.yaml", "v1", "first");
    }

    public void Dispose() => _temp.Dispose();

    private string Commit(string file, string content, string message)
    {
        var path = Path.Combine(_origin, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        using var repo = new Repository(_origin);
        Commands.Stage(repo, "*");
        return repo.Commit(message, Author, Author).Sha;
    }

    private string OriginBranch()
    {
        using var repo = new Repository(_origin);
        return repo.Head.FriendlyName;
    }

    private LibGit2RepositorySource CreateSource()
    {
        var options = new JobControllerOptions
        {
            LocalPath = _temp.Combine("clone"),
            Repository = new GitRepositoryOptions { Url = _origin, Branch = OriginBranch() },
        };
        return new LibGit2RepositorySource(Microsoft.Extensions.Options.Options.Create(options), NullLogger<LibGit2RepositorySource>.Instance);
    }

    [Fact]
    public async Task FirstSync_Clones()
    {
        using var source = CreateSource();

        var snap = await source.SyncAsync(CancellationToken.None);

        Assert.True(snap.Changed);
        Assert.Equal("v1", File.ReadAllText(Path.Combine(snap.RootPath, "tasks/a/task.yaml")));
        Assert.Equal(40, snap.Revision.Length);
    }

    [Fact]
    public async Task SecondSync_WithoutNewCommits_IsUnchanged()
    {
        using var source = CreateSource();
        var first = await source.SyncAsync(CancellationToken.None);

        var second = await source.SyncAsync(CancellationToken.None);

        Assert.False(second.Changed);
        Assert.Equal(first.Revision, second.Revision);
    }

    [Fact]
    public async Task NewCommit_IsFetchedAndCheckedOut()
    {
        using var source = CreateSource();
        await source.SyncAsync(CancellationToken.None);
        var sha = Commit("tasks/a/task.yaml", "v2", "second");

        var snap = await source.SyncAsync(CancellationToken.None);

        Assert.True(snap.Changed);
        Assert.Equal(sha, snap.Revision);
        Assert.Equal("v2", File.ReadAllText(Path.Combine(snap.RootPath, "tasks/a/task.yaml")));
    }

    [Fact]
    public async Task LocalModifications_AreDiscarded()
    {
        using var source = CreateSource();
        var snap = await source.SyncAsync(CancellationToken.None);
        var file = Path.Combine(snap.RootPath, "tasks/a/task.yaml");
        File.WriteAllText(file, "tampered");

        await source.SyncAsync(CancellationToken.None);

        Assert.Equal("v1", File.ReadAllText(file));
    }

    [Fact]
    public async Task HistoryRewrite_IsFollowed()
    {
        using var source = CreateSource();
        await source.SyncAsync(CancellationToken.None);
        using (var repo = new Repository(_origin))
        {
            repo.Reset(ResetMode.Hard, repo.Head.Tip); // no-op anchor
        }

        // Rewrite origin's history: amend the only commit.
        File.WriteAllText(Path.Combine(_origin, "tasks/a/task.yaml"), "rewritten");
        string amended;
        using (var repo = new Repository(_origin))
        {
            Commands.Stage(repo, "*");
            amended = repo.Commit("amended", Author, Author, new CommitOptions { AmendPreviousCommit = true }).Sha;
        }

        var snap = await source.SyncAsync(CancellationToken.None);

        Assert.Equal(amended, snap.Revision);
        Assert.Equal("rewritten", File.ReadAllText(Path.Combine(snap.RootPath, "tasks/a/task.yaml")));
    }

    [Fact]
    public async Task UnknownBranch_Throws()
    {
        var options = new JobControllerOptions
        {
            LocalPath = _temp.Combine("clone"),
            Repository = new GitRepositoryOptions { Url = _origin, Branch = "does-not-exist" },
        };
        using var source = new LibGit2RepositorySource(Microsoft.Extensions.Options.Options.Create(options), NullLogger<LibGit2RepositorySource>.Instance);

        await Assert.ThrowsAnyAsync<Exception>(() => source.SyncAsync(CancellationToken.None));
    }

    [Fact]
    public async Task CorruptCloneFolder_IsReplaced()
    {
        _temp.Write("clone/garbage.txt", "x");
        using var source = CreateSource();

        var snap = await source.SyncAsync(CancellationToken.None);

        Assert.True(snap.Changed);
        Assert.False(File.Exists(Path.Combine(snap.RootPath, "garbage.txt")));
    }
}
