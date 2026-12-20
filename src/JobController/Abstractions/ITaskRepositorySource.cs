namespace JobController.Abstractions;

/// <summary>A synchronised, read-only checkout of the tasks repository. The default implementation uses LibGit2Sharp.</summary>
public interface ITaskRepositorySource
{
    /// <summary>Clones the repository if needed, otherwise fetches and fast-forwards. Returns the checked-out commit.</summary>
    Task<RepositorySnapshot> SyncAsync(CancellationToken cancellationToken);
}

/// <param name="RootPath">Absolute path of the working tree.</param>
/// <param name="Revision">Commit SHA that is checked out.</param>
/// <param name="Changed">True when the revision differs from the previous sync.</param>
public sealed record RepositorySnapshot(string RootPath, string Revision, bool Changed);
