using System.Text.Json.Serialization;

namespace JobController.Contracts.Jobs;

/// <summary>Lifecycle of a job as tracked by the controller.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JobState
{
    /// <summary>Waiting for an executor with free capacity.</summary>
    Queued,

    /// <summary>Handed to an executor that has not yet confirmed it started.</summary>
    Assigned,

    /// <summary>Executing on an executor.</summary>
    Running,

    Succeeded,
    Failed,
    Cancelled,
    TimedOut,
}

public static class JobStateExtensions
{
    /// <summary>True for states a job never leaves.</summary>
    public static bool IsTerminal(this JobState state) =>
        state is JobState.Succeeded or JobState.Failed or JobState.Cancelled or JobState.TimedOut;
}
