namespace JobController.Contracts.Jobs;

/// <summary>
/// Describes the prompts to run for a <see cref="JobKind.Ai"/> job. Every prompt runs against its own pristine checkout of the same
/// clone, and every response must be a JSON document; replies that are not are retried.
/// </summary>
public sealed class AiSpec
{
    /// <summary>A single prompt (shorthand). Runs before everything in <see cref="Prompts"/>.</summary>
    public string? Prompt { get; init; }

    /// <summary>More prompts to run against the same repository. The job's result reports each one.</summary>
    public List<AiPrompt> Prompts { get; init; } = [];

    /// <summary>Default OpenCode model (<c>provider/model</c>, or a LiteLLM model name when the executor uses LiteLLM).</summary>
    public string? Model { get; init; }

    /// <summary>Default OpenCode agent name.</summary>
    public string? Agent { get; init; }

    /// <summary>Tries per prompt (first try included) when it fails, times out or answers with invalid JSON. Null uses the executor's setting.</summary>
    public int? MaxAttempts { get; init; }

    /// <summary>Time limit for one try of one prompt. Null uses the executor's setting.</summary>
    public int? PromptTimeoutSeconds { get; init; }

    /// <summary>How many prompts may run at the same time. Null uses the executor's setting (default 1).</summary>
    public int? MaxParallelPrompts { get; init; }

    /// <summary>All prompts in order: <see cref="Prompt"/> first, then <see cref="Prompts"/>.</summary>
    public IEnumerable<AiPrompt> AllPrompts() =>
        (string.IsNullOrWhiteSpace(Prompt) ? [] : new[] { new AiPrompt { Prompt = Prompt } }).Concat(Prompts);
}
