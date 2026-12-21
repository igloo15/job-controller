using JobController.Models;
using JobController.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.Execution;

/// <summary>Python via a <c>python</c> child process. See docs/scripting.md for the contract.</summary>
internal sealed class PythonProcessExecutor(IOptions<JobControllerOptions> options, ILoggerFactory loggers) : ProcessScriptExecutor(loggers)
{
    public override IReadOnlyCollection<ScriptLanguage> Languages { get; } = [ScriptLanguage.Python];

    protected override string Runtime => "Python";

    protected override string EntryPoint => ShimStore.GetPath("bootstrap.py");

    protected override string ExecutableOption => "JobController:Python:Executable";

    protected override string Executable => options.Value.Python.Executable;

    protected override void ConfigureEnvironment(IDictionary<string, string?> environment)
    {
        environment["PYTHONUTF8"] = "1";
        environment["PYTHONUNBUFFERED"] = "1";
    }
}

/// <summary>
/// C# in a separate <c>dotnet</c> process (<see cref="CSharpIsolation.Process"/>): killable on timeout and cancel and isolated from the
/// host. The worker (JobController.ScriptHost) is deployed next to the application and compiles the script on every run.
/// </summary>
internal sealed class CSharpProcessExecutor(IOptions<JobControllerOptions> options, ILoggerFactory loggers) : ProcessScriptExecutor(loggers)
{
    private static readonly string WorkerPath = Path.Combine(AppContext.BaseDirectory, "scripthost", "JobController.ScriptHost.dll");

    public override IReadOnlyCollection<ScriptLanguage> Languages { get; } = [ScriptLanguage.CSharp];

    protected override string Runtime => "dotnet";

    protected override string ExecutableOption => "JobController:CSharp:Executable";

    protected override string Executable => options.Value.CSharp.Executable;

    protected override string EntryPoint => File.Exists(WorkerPath)
        ? WorkerPath
        : throw new ScriptException(
            $"The C# process executor needs the JobController.ScriptHost worker at '{WorkerPath}', but it was not found. " +
            "It is copied next to the application by the JobController package; check that it was deployed, or set JobController:CSharp:Isolation to InProcess.");
}

/// <summary>TypeScript via a Node (default) or Bun child process. See docs/scripting.md for the contract.</summary>
internal sealed class NodeProcessExecutor(IOptions<JobControllerOptions> options, ILoggerFactory loggers) : ProcessScriptExecutor(loggers)
{
    public override IReadOnlyCollection<ScriptLanguage> Languages { get; } = [ScriptLanguage.TypeScript];

    protected override string Runtime => "the TypeScript runtime";

    protected override string EntryPoint => ShimStore.GetPath("bootstrap.mjs");

    protected override string ExecutableOption => "JobController:TypeScript:Executable";

    protected override string Executable => options.Value.TypeScript.Executable;

    protected override IEnumerable<string> LeadingArguments => options.Value.TypeScript.Arguments;
}
