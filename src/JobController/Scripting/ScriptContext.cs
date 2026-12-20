using Microsoft.Extensions.Logging;

namespace JobController.Scripting;

/// <summary>
/// The <c>ctx</c> object handed to in-process scripts (C#, JavaScript and Lua see the same members).
/// Scripts running in a child process (Python, TypeScript) receive an equivalent object built from JSON.
/// </summary>
public sealed class ScriptContext
{
    internal ScriptContext(
        string taskId, Guid runId, int attempt, string trigger,
        IReadOnlyDictionary<string, object?> parameters, ScriptLog log, CancellationToken cancellationToken)
    {
        TaskId = taskId;
        RunId = runId;
        Attempt = attempt;
        Trigger = trigger;
        Parameters = parameters;
        Log = log;
        CancellationToken = cancellationToken;
    }

    public string TaskId { get; }

    public Guid RunId { get; }

    /// <summary>1 on the first attempt, then increases with each retry.</summary>
    public int Attempt { get; }

    /// <summary><c>schedule</c>, <c>startup</c> or <c>manual</c>.</summary>
    public string Trigger { get; }

    /// <summary>The <c>parameters</c> map from <c>task.yaml</c>. Numbers are <see cref="long"/> or <see cref="double"/>, maps are dictionaries, lists are <c>List&lt;object?&gt;</c>.</summary>
    public IReadOnlyDictionary<string, object?> Parameters { get; }

    public ScriptLog Log { get; }

    /// <summary>Cancelled on timeout, manual cancel or host shutdown. Long-running C# scripts should observe it.</summary>
    public CancellationToken CancellationToken { get; }

    public bool IsCancelled => CancellationToken.IsCancellationRequested;
}

/// <summary>Writes to the host's <see cref="ILogger"/> under the category <c>JobController.Scripts.&lt;taskId&gt;</c>.</summary>
public sealed class ScriptLog
{
    private readonly ILogger _logger;

    internal ScriptLog(ILogger logger) => _logger = logger;

    public void Debug(string message) => Write(LogLevel.Debug, message);

    public void Info(string message) => Write(LogLevel.Information, message);

    public void Warn(string message) => Write(LogLevel.Warning, message);

    public void Error(string message) => Write(LogLevel.Error, message);

    internal void Write(LogLevel level, string message) => _logger.Log(level, "{Message}", message);
}
