using JobController.Abstractions;
using JobController.Contracts.Jobs;

namespace JobController.Storage;

/// <summary>A job as held by the <see cref="IJobStore"/>. Includes secrets, so never expose it directly.</summary>
public sealed class JobRecord
{
    public Guid Id { get; set; }
    public required JobSubmission Submission { get; set; }
    public string Name { get; set; } = "";
    public JobState State { get; set; }
    public int Attempt { get; set; }
    public Guid? ExecutorId { get; set; }
    public bool CancelRequested { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>Last time the job was assigned or heard from.</summary>
    public DateTimeOffset LastActivity { get; set; }
    public JobResult? Result { get; set; }
    public string? Error { get; set; }
    public List<string> Logs { get; set; } = [];
    public bool LogsTruncated { get; set; }

    internal JobInfo ToInfo(string? executorName) => new()
    {
        Id = Id,
        Name = Name,
        Kind = Submission.Kind,
        State = State,
        Tags = [.. Submission.Tags],
        Priority = Submission.Priority,
        Attempt = Attempt,
        MaxAttempts = Submission.MaxAttempts,
        ExecutorId = ExecutorId,
        ExecutorName = executorName,
        CancelRequested = CancelRequested,
        Trigger = Submission.Trigger,
        SubmittedBy = Submission.SubmittedBy,
        Metadata = new(Submission.Metadata),
        CreatedAt = CreatedAt,
        StartedAt = StartedAt,
        FinishedAt = FinishedAt,
        Result = Result,
        Error = Error,
    };
}
