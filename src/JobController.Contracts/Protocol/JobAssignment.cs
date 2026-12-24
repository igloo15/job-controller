using JobController.Contracts.Jobs;

namespace JobController.Contracts.Protocol;

/// <summary>A job handed to an executor.</summary>
public sealed class JobAssignment
{
    public required Guid JobId { get; init; }
    public required int Attempt { get; init; }

    /// <summary>Display name (the submission's name, or one the controller generated).</summary>
    public string Name { get; init; } = "";

    /// <summary>When the job was submitted to the controller.</summary>
    public DateTimeOffset CreatedAt { get; init; }
    public required JobSubmission Job { get; init; }
}
