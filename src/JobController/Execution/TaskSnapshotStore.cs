using JobController.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.Execution;

/// <summary>
/// Immutable copies of task folders, one per content hash: <c>&lt;StatePath&gt;/snapshots/&lt;folder&gt;/&lt;hash&gt;/</c>.
/// Tasks always execute from a snapshot, never from the live git working tree, so a sync that resets the tree cannot change
/// files under a running script, and the previous version of a task is still available when a new commit breaks it
/// (including after a restart).
/// </summary>
internal sealed partial class TaskSnapshotStore
{
    private const int KeepPerFolder = 5;

    private readonly string _root;
    private readonly ILogger<TaskSnapshotStore> _logger;

    public TaskSnapshotStore(IOptions<JobControllerOptions> options, ILogger<TaskSnapshotStore> logger)
    {
        _root = Path.Combine(StatePaths.Resolve(options.Value), "snapshots");
        _logger = logger;
    }

    /// <summary>Copies <paramref name="sourceDirectory"/> into the store (once per hash) and returns the snapshot directory.</summary>
    public string Materialize(string folder, string contentHash, string sourceDirectory)
    {
        var target = Path.Combine(_root, folder, contentHash.Length > 16 ? contentHash[..16] : contentHash);
        if (Directory.Exists(target))
        {
            Touch(target);
            return target;
        }

        var temp = target + ".tmp-" + Guid.NewGuid().ToString("N");
        Copy(sourceDirectory, temp);
        try
        {
            Directory.Move(temp, target);
        }
        catch (IOException) when (Directory.Exists(target))
        {
            Directory.Delete(temp, recursive: true); // another writer won the race; theirs is identical
        }

        Prune(folder, keep: target);
        return target;
    }

    /// <summary>Names of every folder that has at least one snapshot.</summary>
    public IReadOnlyList<string> Folders()
        => Directory.Exists(_root) ? [.. Directory.EnumerateDirectories(_root).Select(d => Path.GetFileName(d)!)] : [];

    /// <summary>The most recently used snapshot of a folder, or <c>null</c>.</summary>
    public string? Latest(string folder)
    {
        var dir = Path.Combine(_root, folder);
        return Directory.Exists(dir)
            ? Directory.EnumerateDirectories(dir).Where(d => !d.Contains(".tmp-", StringComparison.Ordinal))
                .OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault()
            : null;
    }

    private void Prune(string folder, string keep)
    {
        try
        {
            var stale = Directory.EnumerateDirectories(Path.Combine(_root, folder))
                .Where(d => d != keep && !d.Contains(".tmp-", StringComparison.Ordinal))
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .Skip(KeepPerFolder - 1);
            foreach (var dir in stale)
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch (IOException ex)
        {
            LogPruneFailed(_logger, folder, ex);
        }
    }

    private static void Touch(string dir)
    {
        try
        {
            Directory.SetLastWriteTimeUtc(dir, DateTime.UtcNow);
        }
        catch (IOException)
        {
            // best effort: only affects which snapshot is considered the newest
        }
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }

        foreach (var sub in Directory.GetDirectories(from))
        {
            Copy(sub, Path.Combine(to, Path.GetFileName(sub)));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not prune old snapshots of '{Folder}'")]
    private static partial void LogPruneFailed(ILogger logger, string folder, Exception exception);
}

/// <summary>Resolves <see cref="JobControllerOptions.StatePath"/>, defaulting to a per-repository folder under the system temp path.</summary>
internal static class StatePaths
{
    public static string Resolve(JobControllerOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.StatePath))
        {
            return options.StatePath;
        }

        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"{options.Repository.Url}\n{options.Repository.Branch}")))[..16];
        return Path.Combine(Path.GetTempPath(), "JobController", "state", key);
    }
}
