using JobController.Abstractions;
using JobController.Execution;
using JobController.Models;
using Microsoft.Extensions.Logging;

namespace JobController.Tests;

public sealed class JavaScriptExecutorTests : IDisposable
{
    private readonly ScriptHarness _h = new();
    private readonly JavaScriptScriptExecutor _executor;

    public JavaScriptExecutorTests() => _executor = new JavaScriptScriptExecutor(_h.Logs);

    public void Dispose() => _h.Dispose();

    private Task<ScriptResult> Run(string code, Dictionary<string, object?>? p = null, CancellationToken ct = default)
        => _h.RunAsync(_executor, ScriptLanguage.JavaScript, "main.js", code, p, ct);

    [Fact]
    public async Task MainReceivesContext_AndReturnsJson()
    {
        var result = await Run("""
            function main(ctx) {
              ctx.log.info('hello ' + ctx.taskId + ' #' + ctx.attempt + ' ' + ctx.trigger);
              console.warn('careful', { a: 1 });
              return { days: ctx.parameters.days, list: ctx.parameters.list.map(function (x) { return x * 2; }), ratio: ctx.parameters.ratio };
            }
            """, new() { ["days"] = 30L, ["list"] = new List<object?> { 1L, 2L }, ["ratio"] = 1.5 });

        Assert.Equal("""{"days":30,"list":[2,4],"ratio":1.5}""", result.Output);
        Assert.Contains("hello script-task #2 manual", _h.Logs.Messages(LogLevel.Information));
        Assert.Contains("""careful {"a":1}""", _h.Logs.Messages(LogLevel.Warning));
    }

    [Fact]
    public async Task UndefinedReturn_GivesNullOutput()
        => Assert.Null((await Run("function main(ctx) { }")).Output);

    [Fact]
    public async Task AsyncMain_IsAwaited()
        => Assert.Equal("5", (await Run("async function main(ctx) { return await Promise.resolve(5); }")).Output);

    [Fact]
    public async Task MissingMain_Fails()
    {
        var ex = await Assert.ThrowsAsync<ScriptException>(() => Run("var x = 1;"));

        Assert.Contains("main(ctx)", ex.Message);
    }

    [Fact]
    public async Task ThrownError_AndSyntaxError_AreReported()
    {
        var thrown = await Assert.ThrowsAsync<ScriptException>(() => Run("function main(ctx) { throw new Error('bad thing'); }"));
        var syntax = await Assert.ThrowsAsync<ScriptException>(() => Run("function main(ctx) { return ; ; ) }"));

        Assert.Contains("bad thing", thrown.Message);
        Assert.Contains("Unexpected token", syntax.Message);
    }

    [Fact]
    public async Task NoHostAccess_ClrAndRequireAreUnavailable()
    {
        var ex = await Assert.ThrowsAsync<ScriptException>(() => Run("function main(ctx) { return require('fs'); }"));

        Assert.Contains("require", ex.Message);
    }

    [Fact]
    public async Task Cancellation_InterruptsAnInfiniteLoop()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var started = Environment.TickCount64;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run("function main(ctx) { while (true) { } }", ct: cts.Token));

        Assert.True(Environment.TickCount64 - started < 5000);
    }

    [Fact]
    public async Task RunawayRecursion_IsStopped()
    {
        var ex = await Assert.ThrowsAsync<ScriptException>(() => Run("function f() { return f(); } function main(ctx) { return f(); }"));

        Assert.Contains("JavaScript", ex.Message);
    }
}
