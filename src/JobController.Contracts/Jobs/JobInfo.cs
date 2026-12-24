namespace JobController.Contracts.Jobs;

/// <summary>Public view of a job (never includes secrets).</summary>
public sealed class JobInfo
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public JobKind Kind { get; init; }
    public JobState State { get; init; }
    public List<string> Tags { get; init; } = [];
    public int Priority { get; init; }
    public int Attempt { get; init; }
    public int MaxAttempts { get; init; }
    public Guid? ExecutorId { get; init; }
    public string? ExecutorName { get; init; }
    public bool CancelRequested { get; init; }
    public string? Trigger { get; init; }
    public string? SubmittedBy { get; init; }
    public Dictionary<string, string> Metadata { get; init; } = [];
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public JobResult? Result { get; init; }
    public string? Error { get; init; }
}
