namespace JobController.Contracts.Jobs;

/// <summary>One prompt of an AI job.</summary>
public sealed class AiPrompt
{
    /// <summary>Identifies this prompt in the results. Defaults to <c>prompt-1</c>, <c>prompt-2</c>, ...</summary>
    public string? Name { get; init; }

    /// <summary>The prompt. It must describe the JSON schema of the response.</summary>
    public required string Prompt { get; init; }

    /// <summary>Overrides <see cref="AiSpec.Model"/> for this prompt.</summary>
    public string? Model { get; init; }

    /// <summary>Overrides <see cref="AiSpec.Agent"/> for this prompt.</summary>
    public string? Agent { get; init; }
}
