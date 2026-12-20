using JobController.Models;

namespace JobController.Abstractions;

/// <summary>Reads and validates task folders from a repository snapshot.</summary>
public interface ITaskDefinitionLoader
{
    Task<TaskLoadResult> LoadAsync(RepositorySnapshot snapshot, CancellationToken cancellationToken);
}

/// <summary>Valid definitions plus per-folder validation errors. One bad task never blocks the others.</summary>
public sealed record TaskLoadResult(
    IReadOnlyList<TaskDefinition> Tasks,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Errors);
