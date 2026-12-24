namespace JobController.Contracts.Jobs;

/// <summary>The outcome of one prompt of an AI job.</summary>
public sealed class PromptResult
{
    public string Name { get; init; } = "";
    public string Prompt { get; init; } = "";

    /// <summary>The prompt after <c>{{variables}}</c> were substituted (null when nothing changed).</summary>
    public string? RenderedPrompt { get; init; }
    public bool Succeeded { get; init; }

    /// <summary>How many tries were made.</summary>
    public int Attempts { get; init; }
    public int? ExitCode { get; init; }

    /// <summary>The raw response text of the last try.</summary>
    public string? Output { get; init; }

    /// <summary>The response parsed as JSON (only when <see cref="Succeeded"/>).</summary>
    public System.Text.Json.JsonElement? Json { get; init; }

    /// <summary>Git diff of changes this prompt made in its checkout.</summary>
    public string? Diff { get; init; }

    /// <summary>Why the last try failed (when not <see cref="Succeeded"/>).</summary>
    public string? Error { get; init; }
}
