namespace JobController.Contracts.Jobs;

/// <summary>Outcome of a finished job.</summary>
public sealed class JobResult
{
    public int? ExitCode { get; init; }

    /// <summary>Task: captured standard output. AI: the model's raw response text (a JSON document).</summary>
    public string? Output { get; init; }

    /// <summary>AI jobs: the model's response parsed as a JSON value (the shape is whatever the prompt asked for).</summary>
    public System.Text.Json.JsonElement? Json { get; init; }

    /// <summary>AI jobs with one prompt: the git diff of changes made to the repository.</summary>
    public string? Diff { get; init; }

    /// <summary>AI jobs: one entry per prompt, in order. Present once all prompts have finished.</summary>
    public List<PromptResult>? Responses { get; init; }
}
