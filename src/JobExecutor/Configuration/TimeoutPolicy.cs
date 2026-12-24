namespace JobExecutor.Configuration;

/// <summary>Decides how long a job may run.</summary>
public static class TimeoutPolicy
{
    /// <summary>
    /// Precedence, most specific first: the job's own <c>timeoutSeconds</c>; the task's <c>task.yaml</c> value; the executor's
    /// per-runtime timeout; the executor's default. The result never exceeds <c>MaxTimeoutSeconds</c> when that is set.
    /// </summary>
    public static TimeSpan Resolve(ExecutorOptions options, int? job, int? task, string? runtime)
    {
        var seconds = job
            ?? task
            ?? PerRuntime(options, runtime)
            ?? options.DefaultTimeoutSeconds;
        if (options.MaxTimeoutSeconds > 0)
        {
            seconds = Math.Min(seconds, options.MaxTimeoutSeconds);
        }

        return TimeSpan.FromSeconds(Math.Max(1, seconds));
    }

    private static int? PerRuntime(ExecutorOptions options, string? runtime) =>
        runtime is not null && options.RuntimeTimeoutSeconds.TryGetValue(runtime, out var seconds) ? seconds : null;
}
