using JobController.Abstractions;
using JobController.Execution;
using JobController.Models;
using Microsoft.Extensions.Logging;

namespace JobController.Tests;

public sealed class LuaExecutorTests : IDisposable
{
    private readonly ScriptHarness _h = new();
    private readonly LuaScriptExecutor _executor;

    public LuaExecutorTests() => _executor = new LuaScriptExecutor(_h.Logs);

    public void Dispose() => _h.Dispose();

    private Task<ScriptResult> Run(string code, Dictionary<string, object?>? p = null, CancellationToken ct = default)
        => _h.RunAsync(_executor, ScriptLanguage.Lua, "main.lua", code, p, ct);

    [Fact]
    public async Task MainReceivesContext_AndReturnsJson()
    {
        var result = await Run("""
            function main(ctx)
              ctx.log.info("hi " .. ctx.taskId .. " #" .. ctx.attempt .. " " .. ctx.trigger)
              print("from print")
              return { days = ctx.parameters.days, second = ctx.parameters.list[2], nested = ctx.parameters.map.k, ok = true }
            end
            """, new()
        {
            ["days"] = 30L,
            ["list"] = new List<object?> { 10L, 20L },
            ["map"] = new Dictionary<string, object?> { ["k"] = "v" },
        });

        using var doc = System.Text.Json.JsonDocument.Parse(result.Output!);
        var root = doc.RootElement;
        Assert.Equal(30, root.GetProperty("days").GetInt32());
        Assert.Equal(20, root.GetProperty("second").GetInt32());
        Assert.Equal("v", root.GetProperty("nested").GetString());
        Assert.True(root.GetProperty("ok").GetBoolean());
        Assert.Contains("hi script-task #2 manual", _h.Logs.Messages(LogLevel.Information));
        Assert.Contains("from print", _h.Logs.Messages(LogLevel.Information));
    }

    [Fact]
    public async Task ArraysAndScalars_Serialise()
    {
        Assert.Equal("[1,2,3]", (await Run("function main(ctx) return {1, 2, 3} end")).Output);
        Assert.Equal("\"text\"", (await Run("function main(ctx) return 'text' end")).Output);
        Assert.Equal("1.5", (await Run("function main(ctx) return 1.5 end")).Output);
        Assert.Null((await Run("function main(ctx) end")).Output);
    }

    [Fact]
    public async Task MissingMain_Fails()
    {
        var ex = await Assert.ThrowsAsync<ScriptException>(() => Run("x = 1"));

        Assert.Contains("main(ctx)", ex.Message);
    }

    [Fact]
    public async Task RuntimeAndSyntaxErrors_AreReported()
    {
        var runtime = await Assert.ThrowsAsync<ScriptException>(() => Run("function main(ctx) error('kaboom') end"));
        var syntax = await Assert.ThrowsAsync<ScriptException>(() => Run("function main(ctx"));

        Assert.Contains("kaboom", runtime.Message);
        Assert.Contains("Lua error", syntax.Message);
    }

    [Fact]
    public async Task Sandbox_ExposesNoFileSystemProcessOrModuleLoading()
    {
        // Everything that could touch the host must be absent. (MoonSharp keeps a harmless os table with time functions only.)
        var result = await Run("""
            function main(ctx)
              return {
                io = io == nil,
                execute = os.execute == nil,
                remove = os.remove == nil,
                rename = os.rename == nil,
                getenv = os.getenv == nil,
                exit = os.exit == nil,
                require = require == nil,
                dofile = dofile == nil,
                loadfile = loadfile == nil,
              }
            end
            """);

        using var doc = System.Text.Json.JsonDocument.Parse(result.Output!);
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            Assert.True(property.Value.GetBoolean(), $"{property.Name} should not be available to scripts");
        }
    }

    [Fact]
    public async Task Cancellation_InterruptsAnInfiniteLoop()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var started = Environment.TickCount64;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Run("function main(ctx) while true do end end", ct: cts.Token));

        Assert.True(Environment.TickCount64 - started < 5000);
    }
}
