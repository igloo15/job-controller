namespace JobController.Contracts.Jobs;

/// <summary>Describes the task folder to run for a <see cref="JobKind.Task"/> job.</summary>
public sealed class TaskSpec
{
    /// <summary>Folder inside the repository holding <c>task.yaml</c>. Empty or <c>.</c> means the repository root.</summary>
    public string Path { get; init; } = ".";
}
