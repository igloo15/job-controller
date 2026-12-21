namespace JobController.Scripting;

// A deliberately small copy of the library's ScriptContext/ScriptLog for scripts that run in this worker process, so a task
// written for in-process execution compiles unchanged here. Keep the public members in step with src/JobController/Scripting/ScriptContext.cs.

public sealed class ScriptContext(
    string taskId, Guid runId, int attempt, string trigger,
    IReadOnlyDictionary<string, object?> parameters, IReadOnlyDictionary<string, string> secrets,
    ScriptLog log, CancellationToken cancellationToken)
{
    public string TaskId { get; } = taskId;

    public Guid RunId { get; } = runId;

    public int Attempt { get; } = attempt;

    public string Trigger { get; } = trigger;

    public IReadOnlyDictionary<string, object?> Parameters { get; } = parameters;

    public IReadOnlyDictionary<string, string> Secrets { get; } = secrets;

    public ScriptLog Log { get; } = log;

    /// <summary>Never cancelled in this process: on timeout or cancel the whole process is killed.</summary>
    public CancellationToken CancellationToken { get; } = cancellationToken;

    public bool IsCancelled => CancellationToken.IsCancellationRequested;
}

#pragma warning disable CA1822 // scripts call these on an instance (ctx.Log.Info), so they cannot be static
public sealed class ScriptLog
{
    public void Debug(string message) => Write("DEBUG", message);

    public void Info(string message) => Write("INFO", message);

    public void Warn(string message) => Write("WARN", message);

    public void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message) => Console.Error.WriteLine($"{level}: {message}");
}
