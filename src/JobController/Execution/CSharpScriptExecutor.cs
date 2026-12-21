using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobController.Abstractions;
using JobController.Models;
using JobController.Options;
using JobController.Scripting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.Execution;

/// <summary>The globals visible to a <c>.csx</c> task: just <c>ctx</c>.</summary>
public sealed class CSharpScriptGlobals
{
#pragma warning disable IDE1006, CA1051 // Naming/visibility: scripts reference this as the lower-case field `ctx`.
    public ScriptContext ctx = null!;
#pragma warning restore IDE1006, CA1051
}

/// <summary>
/// C# via Roslyn scripting, in-process. The compiled script is cached per task and recompiled when the file changes.
/// A script that ignores <see cref="ScriptContext.CancellationToken"/> is abandoned on cancel or timeout (the run ends, but its
/// thread keeps running) because managed code cannot be aborted safely.
/// </summary>
internal sealed class CSharpInProcessExecutor(ILoggerFactory loggers) : IScriptExecutor
{
    private static readonly ScriptOptions Options = ScriptOptions.Default
        .AddReferences(
            typeof(Enumerable).Assembly,
            typeof(JsonSerializer).Assembly,
            typeof(HttpClient).Assembly,
            typeof(Regex).Assembly,
            typeof(CSharpScriptGlobals).Assembly)
        .AddImports(
            "System", "System.IO", "System.Linq", "System.Collections.Generic", "System.Text", "System.Text.Json",
            "System.Text.RegularExpressions", "System.Net.Http", "System.Threading", "System.Threading.Tasks", "JobController.Scripting");

    private readonly ConcurrentDictionary<string, (string Hash, ScriptRunner<object?> Runner)> _cache = new();

    public IReadOnlyCollection<ScriptLanguage> Languages { get; } = [ScriptLanguage.CSharp];

    public async Task<ScriptResult> ExecuteAsync(ScriptExecutionContext context, CancellationToken cancellationToken)
    {
        var runner = await GetRunnerAsync(context, cancellationToken).ConfigureAwait(false);
        var globals = new CSharpScriptGlobals { ctx = ScriptSupport.CreateContext(loggers, context, cancellationToken) };

        try
        {
            // Task.Run: Roslyn runs the script synchronously until its first await, which would otherwise block this thread.
            var result = await Task.Run(() => runner(globals, cancellationToken), CancellationToken.None)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
            return new ScriptResult(ScriptSupport.ToJson(result));
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not ScriptException)
        {
            throw new ScriptException($"{ex.GetType().Name}: {ex.Message}", ex);
        }
    }

    private async Task<ScriptRunner<object?>> GetRunnerAsync(ScriptExecutionContext context, CancellationToken ct)
    {
        var code = await File.ReadAllTextAsync(context.ScriptPath, ct).ConfigureAwait(false);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code)));
        if (_cache.TryGetValue(context.Task.Id, out var cached) && cached.Hash == hash)
        {
            return cached.Runner;
        }

        var directory = Path.GetDirectoryName(context.ScriptPath)!;
        var options = Options
            .WithFilePath(context.ScriptPath)
            .WithSourceResolver(new SourceFileResolver([], directory)); // enables `#load "helpers.csx"` next to the script

        var runner = await Task.Run(() =>
        {
            var script = CSharpScript.Create<object?>(code, options, typeof(CSharpScriptGlobals));
            var errors = script.Compile(ct).Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            if (errors.Length > 0)
            {
                throw new ScriptException("Compilation failed:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
            }

            return script.CreateDelegate(ct);
        }, ct).ConfigureAwait(false);

        _cache[context.Task.Id] = (hash, runner);
        return runner;
    }
}

/// <summary>Chooses between in-process and out-of-process C# execution from <see cref="JobControllerOptions.CSharp"/>.</summary>
internal sealed class CSharpScriptExecutor(
    IOptions<JobControllerOptions> options, CSharpInProcessExecutor inProcess, CSharpProcessExecutor process) : IScriptExecutor
{
    public IReadOnlyCollection<ScriptLanguage> Languages { get; } = [ScriptLanguage.CSharp];

    public Task<ScriptResult> ExecuteAsync(ScriptExecutionContext context, CancellationToken cancellationToken)
        => options.Value.CSharp.Isolation == CSharpIsolation.Process
            ? process.ExecuteAsync(context, cancellationToken)
            : inProcess.ExecuteAsync(context, cancellationToken);
}
