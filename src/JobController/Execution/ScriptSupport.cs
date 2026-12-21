using System.Text.Json;
using JobController.Abstractions;
using JobController.Scripting;
using Microsoft.Extensions.Logging;

namespace JobController.Execution;

/// <summary>A script reported a failure (compile error, thrown exception, bad contract). The message is shown as the run error.</summary>
internal sealed class ScriptException(string message, Exception? inner = null) : Exception(message, inner);

internal static class ScriptSupport
{
    public static string TriggerName(ScriptExecutionContext e) => e.Trigger.ToString().ToLowerInvariant();

    public static ScriptLog CreateLog(ILoggerFactory factory, ScriptExecutionContext e)
        => new(factory.CreateLogger($"JobController.Scripts.{e.Task.Id}"), e.LogSink, new Redactor(e.Secrets.Values));

    public static ScriptContext CreateContext(ILoggerFactory factory, ScriptExecutionContext e, CancellationToken ct)
        => new(e.Task.Id, e.RunId, e.Attempt, TriggerName(e), e.Task.Parameters, e.Secrets, CreateLog(factory, e), ct);

    /// <summary>The JSON payload shared by every language: identity, trigger, parameters.</summary>
    public static string ContextJson(ScriptExecutionContext e, object? extra = null)
        => JsonSerializer.Serialize(new
        {
            taskId = e.Task.Id,
            runId = e.RunId,
            attempt = e.Attempt,
            trigger = TriggerName(e),
            parameters = e.Task.Parameters,
            secrets = e.Secrets,
            script = e.ScriptPath,
            extra,
        });

    public static string? ToJson(object? value) => value is null ? null : JsonSerializer.Serialize(value);
}
