namespace JobController.Contracts.Jobs;

/// <summary>Everything the caller provides to create a job.</summary>
public sealed class JobSubmission
{
    public string? Name { get; init; }
    public JobKind Kind { get; init; } = JobKind.Task;
    public required RepositorySpec Repository { get; init; }

    /// <summary>Required for <see cref="JobKind.Task"/>; defaults to the repository root when omitted.</summary>
    public TaskSpec? Task { get; init; }

    /// <summary>Required for <see cref="JobKind.Ai"/>.</summary>
    public AiSpec? Ai { get; init; }

    /// <summary>The job only runs on executors that advertise every one of these tags.</summary>
    public List<string> Tags { get; init; } = [];

    /// <summary>Why the job was submitted (<c>manual</c>, <c>schedule</c>, <c>webhook</c>, ...). Free text; shown to the job as <c>trigger</c>.</summary>
    public string? Trigger { get; init; }

    /// <summary>Who or what submitted the job (a user, a service name, ...). Shown to the job as <c>submitted_by</c>.</summary>
    public string? SubmittedBy { get; init; }

    /// <summary>Your own key/values (ticket id, customer, region ...). Shown to the job as <c>meta.&lt;key&gt;</c>. Not secret.</summary>
    public Dictionary<string, string> Metadata { get; init; } = [];

    /// <summary>Higher values are dispatched first.</summary>
    public int Priority { get; init; }

    /// <summary>Wall-clock limit enforced by the executor. Null uses the executor's default.</summary>
    public int? TimeoutSeconds { get; init; }

    /// <summary>How many times the job may be started; a job whose executor disappears is re-queued while attempts remain.</summary>
    public int MaxAttempts { get; init; } = 1;

    /// <summary>Plain environment variables for the job process.</summary>
    public Dictionary<string, string> Env { get; init; } = [];

    /// <summary>Environment variables whose values are redacted from logs and results.</summary>
    public Dictionary<string, string> Secrets { get; init; } = [];
}
