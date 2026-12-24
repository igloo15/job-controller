using Microsoft.Extensions.Options;

namespace JobExecutor.Configuration;

/// <summary>Rejects settings the executor cannot work with, so a bad configuration stops it at startup.</summary>
public sealed class ExecutorOptionsValidator : IValidateOptions<ExecutorOptions>
{
    public ValidateOptionsResult Validate(string? name, ExecutorOptions options)
    {
        var errors = new List<string>();
        if (!Uri.TryCreate(options.ControllerUrl, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https"))
        {
            errors.Add("Executor:ControllerUrl must be an absolute http(s) URL, for example http://controller:8080/executor-api.");
        }

        if (string.IsNullOrWhiteSpace(options.Name))
        {
            errors.Add("Executor:Name must not be empty.");
        }

        if (options.MaxParallelTasks < 1)
        {
            errors.Add("Executor:MaxParallelTasks must be at least 1.");
        }

        if (options.PollIntervalSeconds < 0 || options.LongPollSeconds < 0 || options.LogFlushMilliseconds < 1)
        {
            errors.Add("Executor:PollIntervalSeconds and LongPollSeconds cannot be negative and LogFlushMilliseconds must be positive.");
        }

        if (options.DefaultTimeoutSeconds < 0 || options.MaxTimeoutSeconds < 0 || options.RuntimeTimeoutSeconds.Values.Any(v => v < 0))
        {
            errors.Add("Executor timeouts cannot be negative (MaxTimeoutSeconds 0 means no ceiling).");
        }

        if (options.Ai.MaxAttempts < 1 || options.Ai.MaxParallelPrompts < 1)
        {
            errors.Add("Executor:Ai:MaxAttempts and Executor:Ai:MaxParallelPrompts must be at least 1.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
