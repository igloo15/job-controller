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

    protected override string ShimName => "bootstrap.py";

    protected override string ExecutableOption => "JobController:Python:Executable";

    protected override string Executable => options.Value.Python.Executable;

    protected override void ConfigureEnvironment(IDictionary<string, string?> environment)
    {
        environment["PYTHONUTF8"] = "1";
        environment["PYTHONUNBUFFERED"] = "1";
    }
}

/// <summary>TypeScript via a Node (default) or Bun child process. See docs/scripting.md for the contract.</summary>
internal sealed class NodeProcessExecutor(IOptions<JobControllerOptions> options, ILoggerFactory loggers) : ProcessScriptExecutor(loggers)
{
    public override IReadOnlyCollection<ScriptLanguage> Languages { get; } = [ScriptLanguage.TypeScript];

    protected override string Runtime => "the TypeScript runtime";

    protected override string ShimName => "bootstrap.mjs";

    protected override string ExecutableOption => "JobController:TypeScript:Executable";

    protected override string Executable => options.Value.TypeScript.Executable;

    protected override IEnumerable<string> LeadingArguments => options.Value.TypeScript.Arguments;
}
