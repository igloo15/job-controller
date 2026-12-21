using JobController.Models;
using JobController.Scripting;

namespace JobController.Abstractions;

/// <summary>
/// Runs a script in one language. Register additional implementations to add languages or to replace a default
/// (for example swapping the in-process Jint executor for a Node subprocess).
/// </summary>
public interface IScriptExecutor
{
    /// <summary>Languages this executor handles. If several executors claim a language the last registered wins.</summary>
    IReadOnlyCollection<ScriptLanguage> Languages { get; }

    Task<ScriptResult> ExecuteAsync(ScriptExecutionContext context, CancellationToken cancellationToken);
}

/// <summary>Everything a script needs to run.</summary>
public sealed record ScriptExecutionContext(
    TaskDefinition Task,
    string ScriptPath,
    Guid RunId,
    int Attempt,
    RunTrigger Trigger,
    IServiceProvider Services)
{
    /// <summary>Values of the secrets the task asked for, by name. Never log them: <see cref="ScriptLog"/> masks them for you.</summary>
    public IReadOnlyDictionary<string, string> Secrets { get; init; } = new Dictionary<string, string>();

    /// <summary>Where script log lines are also recorded. May be <c>null</c>.</summary>
    public IScriptLogSink? LogSink { get; init; }
}

/// <param name="Output">Value returned by the script, serialised as JSON; null when none.</param>
public sealed record ScriptResult(string? Output = null);
