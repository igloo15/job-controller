namespace JobExecutor.Configuration;

public sealed class AiOptions
{
    /// <summary>Tries per prompt (first try included) when it fails, times out or returns invalid JSON.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Wait before retry <c>n</c> is <c>n × RetryDelaySeconds</c>.</summary>
    public int RetryDelaySeconds { get; set; } = 2;

    /// <summary>Time limit for one try of one prompt (also bounded by the AI job's overall timeout).</summary>
    public int PromptTimeoutSeconds { get; set; } = 600;

    /// <summary>Prompts of one job that may run at once.</summary>
    public int MaxParallelPrompts { get; set; } = 1;
}
