using JobController.Abstractions;
using JobController.Definitions;
using JobController.Models;
using JobController.Options;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobController.Validation;

/// <summary>Outcome of validating a tasks repository.</summary>
/// <param name="Tasks">Tasks that loaded successfully.</param>
/// <param name="Errors">Problems by task folder name. The key <c>(repository)</c> means the tasks folder itself is missing.</param>
public sealed record ValidationReport(
    IReadOnlyList<TaskDefinition> Tasks,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Checks a checked-out tasks repository exactly as the running app would: YAML syntax, the JSON Schema, cron expressions, time zones,
/// durations, script files, ids. Use it from the <c>jobcontroller validate</c> command in CI so a bad commit fails its pull request
/// instead of failing in production.
/// </summary>
public static class TaskRepositoryValidator
{
    public static async Task<ValidationReport> ValidateAsync(string repositoryPath, string tasksPath = "tasks", CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        var loader = new YamlTaskDefinitionLoader(
            Microsoft.Extensions.Options.Options.Create(new JobControllerOptions { TasksPath = tasksPath }),
            NullLogger<YamlTaskDefinitionLoader>.Instance);

        var result = await loader.LoadAsync(new RepositorySnapshot(Path.GetFullPath(repositoryPath), "local", true), cancellationToken).ConfigureAwait(false);
        return new ValidationReport(result.Tasks, result.Errors);
    }
}
