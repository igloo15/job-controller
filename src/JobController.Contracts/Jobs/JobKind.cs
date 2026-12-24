using System.Text.Json.Serialization;

namespace JobController.Contracts.Jobs;

/// <summary>The kind of work a job asks an executor to perform.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum JobKind
{
    /// <summary>Clone a repository and run a task folder (<c>task.yaml</c> + script) from it.</summary>
    Task,

    /// <summary>Clone a repository and run an AI prompt against it using OpenCode.</summary>
    Ai,
}
