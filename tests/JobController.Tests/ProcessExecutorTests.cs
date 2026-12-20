using JobController.Execution;
using JobController.Models;
using Microsoft.Extensions.Logging;

namespace JobController.Tests;

public sealed class ProcessExecutorTests : IDisposable
{
    private readonly ScriptHarness _h = new();

    public void Dispose() => _h.Dispose();

    private PythonProcessExecutor Python() => new(Microsoft.Extensions.Options.Options.Create(_h.Options), _h.Logs);

    private NodeProcessExecutor Node() => new(Microsoft.Extensions.Options.Options.Create(_h.Options), _h.Logs);

    private static void RequirePython() => Assert.SkipUnless(ScriptHarness.Available("python3"), "python3 is not installed");

    private static void RequireNode() => Assert.SkipUnless(ScriptHarness.Available("node"), "node is not installed");

    // ---- Python ----

    [Fact]
    public async Task Python_ReturnsJson_RoutesLogsAndPrint()
    {
        RequirePython();

        var result = await _h.RunAsync(Python(), ScriptLanguage.Python, "main.py", """
            def main(ctx):
                ctx.log.info(f"hi {ctx.taskId} #{ctx.attempt} {ctx.trigger}")
                ctx.log.warn("careful")
                print("printed line")
                return {"days": ctx.parameters["days"], "list": [x * 2 for x in ctx.parameters["list"]], "ünï": "çödé"}
            """, new() { ["days"] = 30L, ["list"] = new List<object?> { 1L, 2L } });

        using var doc = System.Text.Json.JsonDocument.Parse(result.Output!);
        Assert.Equal(30, doc.RootElement.GetProperty("days").GetInt32());
        Assert.Equal(2, doc.RootElement.GetProperty("list")[0].GetInt32());
        Assert.Equal("çödé", doc.RootElement.GetProperty("ünï").GetString());
        Assert.Contains("hi script-task #2 manual", _h.Logs.Messages(LogLevel.Information));
        Assert.Contains("careful", _h.Logs.Messages(LogLevel.Warning));
        Assert.Contains("printed line", _h.Logs.Messages(LogLevel.Information)); // print() never corrupts the result channel
    }

    [Fact]
    public async Task Python_NoReturn_AndAsyncMain()
    {
        RequirePython();

        Assert.Null((await _h.RunAsync(Python(), ScriptLanguage.Python, "a.py", "def main(ctx):\n    pass\n")).Output);
        Assert.Equal("7", (await _h.RunAsync(Python(), ScriptLanguage.Python, "b.py", "async def main(ctx):\n    return 7\n")).Output);
    }

    [Fact]
    public async Task Python_Failures_CarryTheTraceback()
    {
        RequirePython();

        var raised = await Assert.ThrowsAsync<ScriptException>(
            () => _h.RunAsync(Python(), ScriptLanguage.Python, "a.py", "def main(ctx):\n    raise ValueError('bad input')\n"));
        var noMain = await Assert.ThrowsAsync<ScriptException>(
            () => _h.RunAsync(Python(), ScriptLanguage.Python, "b.py", "x = 1\n"));

        Assert.Contains("exited with code 1", raised.Message);
        Assert.Contains("bad input", raised.Message);
        Assert.Contains("main(ctx)", noMain.Message);
    }

    [Fact]
    public async Task Python_Cancellation_KillsTheProcess()
    {
        RequirePython();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        var started = Environment.TickCount64;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _h.RunAsync(
            Python(), ScriptLanguage.Python, "main.py", "import time\ndef main(ctx):\n    time.sleep(60)\n", ct: cts.Token));

        Assert.True(Environment.TickCount64 - started < 10_000);
    }

    [Fact]
    public async Task MissingInterpreter_GivesAnActionableError()
    {
        _h.Options.Python.Executable = "definitely-not-a-python";

        var ex = await Assert.ThrowsAsync<ScriptException>(
            () => _h.RunAsync(Python(), ScriptLanguage.Python, "main.py", "def main(ctx): pass\n"));

        Assert.Contains("JobController:Python:Executable", ex.Message);
    }

    // ---- TypeScript (Node) ----

    [Fact]
    public async Task TypeScript_RunsWithTypeAnnotations_AndAsyncMain()
    {
        RequireNode();

        var result = await _h.RunAsync(Node(), ScriptLanguage.TypeScript, "main.ts", """
            interface Result { days: number; doubled: number[] }

            export async function main(ctx: any): Promise<Result> {
              ctx.log.info(`hi ${ctx.taskId} #${ctx.attempt} ${ctx.trigger}`);
              console.log('from console');
              const days: number = ctx.parameters.days;
              return { days, doubled: ctx.parameters.list.map((x: number) => x * 2) };
            }
            """, new() { ["days"] = 30L, ["list"] = new List<object?> { 1L, 2L } });

        Assert.Equal("""{"days":30,"doubled":[2,4]}""", result.Output);
        Assert.Contains("hi script-task #2 manual", _h.Logs.Messages(LogLevel.Information));
        Assert.Contains("from console", _h.Logs.Messages(LogLevel.Information));
    }

    [Fact]
    public async Task TypeScript_Failures_AreReported()
    {
        RequireNode();

        var thrown = await Assert.ThrowsAsync<ScriptException>(() => _h.RunAsync(
            Node(), ScriptLanguage.TypeScript, "a.ts", "export function main(ctx: any) { throw new Error('ts boom'); }"));
        var noMain = await Assert.ThrowsAsync<ScriptException>(() => _h.RunAsync(
            Node(), ScriptLanguage.TypeScript, "b.ts", "export const x: number = 1;"));

        Assert.Contains("ts boom", thrown.Message);
        Assert.Contains("main(ctx)", noMain.Message);
    }

    [Fact]
    public async Task TypeScript_Cancellation_KillsTheProcess()
    {
        RequireNode();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        var started = Environment.TickCount64;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _h.RunAsync(
            Node(), ScriptLanguage.TypeScript, "main.ts",
            "export async function main(ctx: any) { await new Promise((r) => setTimeout(r, 60000)); }", ct: cts.Token));

        Assert.True(Environment.TickCount64 - started < 10_000);
    }
}
