namespace JobController.Models;

public enum TaskState
{
    Idle,
    Running,
    Disabled,

    /// <summary>Scheduled firings are skipped until the task is resumed. Manual triggers still work.</summary>
    Paused,

    /// <summary>The definition failed validation; <see cref="TaskStatusInfo.ValidationErrors"/> says why.</summary>
    Invalid,
}

/// <summary>Point-in-time view of a task: its state, current run, last run and next fire time.</summary>
public sealed record TaskStatusInfo
{
    public required string TaskId { get; init; }
    public required TaskState State { get; init; }
    public TaskRun? CurrentRun { get; init; }
    public TaskRun? LastRun { get; init; }
    public DateTimeOffset? NextFireTime { get; init; }
    public IReadOnlyList<string> ValidationErrors { get; init; } = [];
}

/// <summary>One planned firing of a task, used to render the overall schedule.</summary>
public sealed record ScheduledOccurrence(string TaskId, DateTimeOffset FireTime);
