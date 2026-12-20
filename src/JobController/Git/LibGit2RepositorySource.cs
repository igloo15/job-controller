using System.Security.Cryptography;
using System.Text;
using JobController.Abstractions;
using JobController.Options;
using LibGit2Sharp;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.Git;

/// <summary>
/// Default <see cref="ITaskRepositorySource"/> backed by LibGit2Sharp. Clones on first use, then fetches and
/// hard-resets the working tree to <c>origin/&lt;branch&gt;</c>, so force-pushes and history rewrites are handled.
/// The clone is owned by this class: local modifications are discarded.
/// </summary>
internal sealed partial class LibGit2RepositorySource : ITaskRepositorySource, IDisposable
{
    private readonly GitRepositoryOptions _git;
    private readonly string _path;
    private readonly ILogger<LibGit2RepositorySource> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _lastRevision;

    public LibGit2RepositorySource(IOptions<JobControllerOptions> options, ILogger<LibGit2RepositorySource> logger)
    {
        _logger = logger;
        _git = options.Value.Repository;
        _path = options.Value.LocalPath ?? DefaultPath(_git);
    }

    public async Task<RepositorySnapshot> SyncAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // libgit2 is synchronous and blocking; keep it off the caller's thread.
            return await Task.Run(() => Sync(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private RepositorySnapshot Sync(CancellationToken ct)
    {
        string revision;
        if (Repository.IsValid(_path))
        {
            revision = FetchAndReset(ct);
        }
        else
        {
            revision = Clone(ct);
        }

        var changed = revision != _lastRevision;
        _lastRevision = revision;
        if (changed)
        {
            LogRevision(_logger, revision, _git.Branch);
        }

        return new RepositorySnapshot(_path, revision, changed);
    }

    private string Clone(CancellationToken ct)
    {
        if (Directory.Exists(_path))
        {
            // Not a valid repository (interrupted clone, corruption): start clean.
            ForceDelete(_path);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        LogCloning(_logger, _path);
        var cloneOptions = new CloneOptions(FetchOptions(ct)) { BranchName = _git.Branch };
        Repository.Clone(_git.Url, _path, cloneOptions);

        using var repo = new Repository(_path);
        return repo.Head.Tip.Sha;
    }

    private string FetchAndReset(CancellationToken ct)
    {
        using var repo = new Repository(_path);
        var remote = repo.Network.Remotes["origin"];
        if (!string.Equals(remote.Url, _git.Url, StringComparison.Ordinal))
        {
            repo.Network.Remotes.Update("origin", r => r.Url = _git.Url);
        }

        var refSpec = $"+refs/heads/{_git.Branch}:refs/remotes/origin/{_git.Branch}";
        Commands.Fetch(repo, "origin", [refSpec], FetchOptions(ct), logMessage: null);

        var tip = repo.Branches[$"origin/{_git.Branch}"]?.Tip
            ?? throw new InvalidOperationException($"Branch '{_git.Branch}' not found on remote '{_git.Url}'.");

        if (repo.Head.Tip?.Sha != tip.Sha || repo.RetrieveStatus().IsDirty)
        {
            repo.Reset(ResetMode.Hard, tip);
        }

        return tip.Sha;
    }

    private FetchOptions FetchOptions(CancellationToken ct) => new()
    {
        CredentialsProvider = CreateCredentialsProvider(_git.Credentials),
        // Returning false aborts the transfer.
        OnTransferProgress = _ => !ct.IsCancellationRequested,
    };

    private static LibGit2Sharp.Handlers.CredentialsHandler? CreateCredentialsProvider(GitCredentials? c)
    {
        if (c is null)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(c.Password))
        {
            return (_, _, _) => new UsernamePasswordCredentials
            {
                Username = string.IsNullOrEmpty(c.Username) ? "git" : c.Username,
                Password = c.Password,
            };
        }

        return null;
    }

    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "Tasks repository at {Revision} on branch {Branch}")]
    private static partial void LogRevision(ILogger logger, string revision, string branch);

    [LoggerMessage(Level = Microsoft.Extensions.Logging.LogLevel.Information, Message = "Cloning tasks repository into {Path}")]
    private static partial void LogCloning(ILogger logger, string path);

    private static string DefaultPath(GitRepositoryOptions git)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{git.Url}\n{git.Branch}")))[..16];
        return Path.Combine(Path.GetTempPath(), "JobController", key);
    }

    private static void ForceDelete(string path)
    {
        // Git marks pack files read-only, which makes Directory.Delete fail on Windows.
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }
}
