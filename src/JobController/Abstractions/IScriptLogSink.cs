using Microsoft.Extensions.Logging;

namespace JobController.Abstractions;

/// <summary>Receives the lines a script logs, so they can be stored with the run. Provided to executors on <see cref="ScriptExecutionContext.LogSink"/>.</summary>
public interface IScriptLogSink
{
    void Write(LogLevel level, string message);
}
