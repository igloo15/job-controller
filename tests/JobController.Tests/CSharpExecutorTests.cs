using JobController.Abstractions;
using JobController.Execution;
using JobController.Models;
using Microsoft.Extensions.Logging;

namespace JobController.Tests;

public sealed class CSharpExecutorTests : IDisposable
{
    private readonly ScriptHarness _h = new();
    private readonly CSharpInProcessExecutor _executor;

    public CSharpExecutorTests() => _executor = new CSharpInProcessExecutor(_h.Logs);

    public void Dispose() => _h.Dispose();

    private Task<ScriptResult> Run(string code, Dictionary<string, object?>? p = null, CancellationToken ct = default)
        => _h.RunAsync(_executor, ScriptLanguage.CSharp, "main.csx", code, p, ct);

    [Fact]
    public async Task ReturnsValue_SerialisedAsJson_WithContextAndLogging()
    {
        var result = await Run("""
            var days = Convert.ToInt32(ctx.Parameters["days"]);
            ctx.Log.Info($"task {ctx.TaskId} attempt {ctx.Attempt} via {ctx.Trigger}");
            return new { days, doubled = days * 2, names = new[] { "a", "b" }.Select(x => x.ToUpper()) };
            """, new() { ["days"] = 30L });

        Assert.Equal("""{"days":30,"doubled":60,"names":["A","B"]}""", result.Output);
        Assert.Contains("task script-task attempt 2 via manual", _h.Logs.Messages(LogLevel.Information));
        Assert.Contains(_h.Logs.Entries, e => e.Category == "JobController.Scripts.script-task");
    }

    [Fact]
    public async Task NoReturn_GivesNullOutput()
        => Assert.Null((await Run("var x = 1;")).Output);

    [Fact]
    public async Task SupportsAsyncAwaitAndBclTypes()
    {
        var result = await Run("""
            await Task.Delay(5);
            var doc = JsonDocument.Parse("{\"a\":1}");
            return Regex.IsMatch("abc", "b") ? doc.RootElement.GetProperty("a").GetInt32() : -1;
            """);

        Assert.Equal("1", result.Output);
    }

    [Fact]
    public async Task CompileError_IsReportedWithDiagnostics()
    {
        var ex = await Assert.ThrowsAsync<ScriptException>(() => Run("var x = ;"));

        Assert.Contains("Compilation failed", ex.Message);
    }

    [Fact]
    public async Task ThrownException_BecomesScriptException()
    {
        var ex = await Assert.ThrowsAsync<ScriptException>(() => Run("throw new InvalidOperationException(\"nope\");"));

        Assert.Contains("nope", ex.Message);
    }

    [Fact]
    public async Task Cancellation_ReturnsPromptly_EvenForABusyLoop()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var started = Environment.TickCount64;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Run("while (true) { } // ignores ctx.CancellationToken on purpose", ct: cts.Token));

        Assert.True(Environment.TickCount64 - started < 5000);
    }

    [Fact]
    public async Task EditedScript_IsRecompiled()
    {
        Assert.Equal("1", (await Run("return 1;")).Output);
        Assert.Equal("2", (await Run("return 2;")).Output);
    }

    [Fact]
    public async Task LoadDirective_PullsInSiblingFile()
    {
        await _h.RunAsync(_executor, ScriptLanguage.CSharp, "helpers.csx", "int Twice(int x) => x * 2;");

        var result = await Run("#load \"helpers.csx\"\nreturn Twice(21);");

        Assert.Equal("42", result.Output);
    }
}
