namespace JobController.Models;

public enum TaskRunStatus
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Cancelled,
    TimedOut,
}

public enum RunTrigger
{
    Schedule,
    Startup,
    Manual,
}

/// <summary>A single execution of a task.</summary>
public sealed record TaskRun
{
    public required Guid RunId { get; init; }
    public required string TaskId { get; init; }
    public required TaskRunStatus Status { get; init; }
    public required RunTrigger Trigger { get; init; }
    public required DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? CompletedAt { get; init; }
    public int Attempt { get; init; } = 1;

    /// <summary>Commit of the task definition that was executed.</summary>
    public string? Revision { get; init; }

    /// <summary>JSON-serialised value returned by the script, if any.</summary>
    public string? Output { get; init; }

    public string? Error { get; init; }
}
