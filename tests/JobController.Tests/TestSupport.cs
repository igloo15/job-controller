using JobController.Abstractions;
using JobController.Models;

namespace JobController.Tests;

internal sealed class FakeExecutor(
    Func<ScriptExecutionContext, CancellationToken, Task<ScriptResult>> run,
    params ScriptLanguage[] languages) : IScriptExecutor
{
    public IReadOnlyCollection<ScriptLanguage> Languages { get; } = languages.Length > 0 ? languages : [ScriptLanguage.Python];

    public int Calls;

    public Task<ScriptResult> ExecuteAsync(ScriptExecutionContext context, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Calls);
        return run(context, cancellationToken);
    }
}

internal static class Tasks
{
    public static JobController.Scheduling.TaskEntry Entry(TaskDefinition def, string? directory = null)
        => new(def, DateTimeOffset.UtcNow, null, [], directory ?? Path.GetTempPath());

    public static TaskDefinition Make(
        string id = "t",
        bool enabled = true,
        TaskSchedule? schedule = null,
        ExecutionSettings? execution = null,
        string hash = "h1",
        string? path = null,
        bool runOnStartup = false)
        => new()
        {
            Id = id,
            Name = id,
            Enabled = enabled,
            Schedule = schedule ?? new TaskSchedule { Cron = "0 0 * * * ?", RunOnStartup = runOnStartup },
            Script = new ScriptReference(ScriptLanguage.Python, "main.py"),
            Execution = execution ?? new ExecutionSettings(),
            Path = path ?? $"tasks/{id}",
            Revision = "rev",
            ContentHash = hash,
        };

    public static async Task WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Condition was not met in time.");
            }

            await Task.Delay(10);
        }
    }
}
