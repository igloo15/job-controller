using JobController.Execution;
using JobController.Models;
using JobController.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.Tests;

public sealed class CSharpProcessExecutorTests : IDisposable
{
    private readonly ScriptHarness _h = new();

    public void Dispose() => _h.Dispose();

    [Fact]
    public async Task RunsScriptInWorkerProcess_WithContextAndLogs()
    {
        var executor = new CSharpProcessExecutor(Microsoft.Extensions.Options.Options.Create(new JobControllerOptions()), _h.Logs);
        var result = await _h.RunAsync(executor, ScriptLanguage.CSharp, "main.csx", """
            ctx.Log.Info($"hello {ctx.TaskId}");
            return new { pid = Environment.ProcessId, n = Convert.ToInt32(ctx.Parameters["n"]) * 2 };
            """, new() { ["n"] = 21L });

        Assert.Contains("\"n\":42", result.Output);
        Assert.DoesNotContain($"\"pid\":{Environment.ProcessId}", result.Output);
        Assert.Contains("hello script-task", _h.Logs.Messages(LogLevel.Information));
    }
}
