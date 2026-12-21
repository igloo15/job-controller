using System.Text;
using System.Text.Json;
using JobController.Abstractions;
using JobController.Models;
using Microsoft.Extensions.Logging;
using MoonSharp.Interpreter;
using ScriptExecutionContext = JobController.Abstractions.ScriptExecutionContext;

namespace JobController.Execution;

/// <summary>
/// Lua via MoonSharp (Lua 5.2), in-process and soft-sandboxed (no <c>io</c>, <c>os</c> or <c>require</c>). The script defines
/// <c>function main(ctx)</c>. Execution runs as a coroutine that yields every few thousand instructions so cancellation and
/// timeouts are honoured even inside a tight loop.
/// </summary>
internal sealed class LuaScriptExecutor(ILoggerFactory loggers) : IScriptExecutor
{
    private const int YieldEveryInstructions = 2000;
    private const int MaxJsonDepth = 64;

    public IReadOnlyCollection<ScriptLanguage> Languages { get; } = [ScriptLanguage.Lua];

    public async Task<ScriptResult> ExecuteAsync(ScriptExecutionContext context, CancellationToken cancellationToken)
    {
        var code = await File.ReadAllTextAsync(context.ScriptPath, cancellationToken).ConfigureAwait(false);
        var log = ScriptSupport.CreateLog(loggers, context);

        return await Task.Run(() => Run(context, code, log, cancellationToken), CancellationToken.None)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ScriptResult Run(ScriptExecutionContext context, string code, Scripting.ScriptLog log, CancellationToken ct)
    {
        try
        {
            var script = new Script(CoreModules.Preset_SoftSandbox);
            script.Options.DebugPrint = s => log.Info(s);

            var chunk = script.LoadString(code, null, Path.GetFileName(context.ScriptPath));
            Resume(script, chunk, [], ct);

            var main = script.Globals.Get("main");
            if (main.Type != DataType.Function)
            {
                throw new ScriptException("The script must define a function main(ctx).");
            }

            var result = Resume(script, main, [DynValue.NewTable(BuildContext(script, context, log))], ct);
            return new ScriptResult(ToJson(result));
        }
        catch (InterpreterException ex)
        {
            throw new ScriptException($"Lua error: {ex.DecoratedMessage ?? ex.Message}", ex);
        }
    }

    /// <summary>Runs <paramref name="function"/> to completion as a coroutine, checking the token whenever it auto-yields.</summary>
    private static DynValue Resume(Script script, DynValue function, DynValue[] args, CancellationToken ct)
    {
        var coroutine = script.CreateCoroutine(function).Coroutine;
        coroutine.AutoYieldCounter = YieldEveryInstructions;

        var result = coroutine.Resume(args);
        while (coroutine.State != CoroutineState.Dead)
        {
            ct.ThrowIfCancellationRequested();
            result = coroutine.Resume();
        }

        return result;
    }

    private static Table BuildContext(Script script, ScriptExecutionContext e, Scripting.ScriptLog log)
    {
        var logTable = new Table(script);
        logTable["debug"] = LogFunction(log.Debug);
        logTable["info"] = LogFunction(log.Info);
        logTable["warn"] = LogFunction(log.Warn);
        logTable["error"] = LogFunction(log.Error);

        var ctx = new Table(script);
        ctx["taskId"] = e.Task.Id;
        ctx["runId"] = e.RunId.ToString();
        ctx["attempt"] = e.Attempt;
        ctx["trigger"] = ScriptSupport.TriggerName(e);
        ctx["parameters"] = FromClr(script, e.Task.Parameters);
        ctx["secrets"] = FromClr(script, e.Secrets.ToDictionary(kv => kv.Key, kv => (object?)kv.Value));
        ctx["log"] = logTable;
        return ctx;
    }

    private static DynValue LogFunction(Action<string> write)
        => DynValue.NewCallback((_, args) =>
        {
            write(args.Count > 0 ? args[0].CastToString() ?? "" : "");
            return DynValue.Nil;
        });

    private static DynValue FromClr(Script script, object? value)
    {
        switch (value)
        {
            case null:
                return DynValue.Nil;
            case bool b:
                return DynValue.NewBoolean(b);
            case string s:
                return DynValue.NewString(s);
            case long l:
                return DynValue.NewNumber(l);
            case double d:
                return DynValue.NewNumber(d);
            case IReadOnlyDictionary<string, object?> map:
                {
                    var table = new Table(script);
                    foreach (var (k, v) in map)
                    {
                        table[k] = FromClr(script, v);
                    }

                    return DynValue.NewTable(table);
                }

            case IEnumerable<object?> list:
                {
                    var table = new Table(script);
                    var i = 1;
                    foreach (var item in list)
                    {
                        table[i++] = FromClr(script, item);
                    }

                    return DynValue.NewTable(table);
                }

            default:
                return DynValue.NewString(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    private static string? ToJson(DynValue value)
    {
        if (value.Type == DataType.Tuple)
        {
            value = value.Tuple.Length > 0 ? value.Tuple[0] : DynValue.Nil;
        }

        if (value.IsNil() || value.Type == DataType.Void)
        {
            return null;
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer, value, 0);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Write(Utf8JsonWriter w, DynValue v, int depth)
    {
        if (depth > MaxJsonDepth)
        {
            throw new ScriptException("The returned Lua value is nested too deeply (or contains a cycle).");
        }

        switch (v.Type)
        {
            case DataType.Boolean:
                w.WriteBooleanValue(v.Boolean);
                break;
            case DataType.Number:
                if (v.Number == Math.Floor(v.Number) && Math.Abs(v.Number) < 9e15)
                {
                    w.WriteNumberValue((long)v.Number);
                }
                else
                {
                    w.WriteNumberValue(v.Number);
                }

                break;
            case DataType.String:
                w.WriteStringValue(v.String);
                break;
            case DataType.Table:
                WriteTable(w, v.Table, depth);
                break;
            default:
                w.WriteNullValue(); // nil, functions, userdata: not representable
                break;
        }
    }

    private static void WriteTable(Utf8JsonWriter w, Table table, int depth)
    {
        // A table whose keys are exactly 1..n is a JSON array; anything else is an object with stringified keys.
        var isArray = table.Length > 0 && table.Pairs.Count() == table.Length;
        if (isArray)
        {
            w.WriteStartArray();
            for (var i = 1; i <= table.Length; i++)
            {
                Write(w, table.Get(i), depth + 1);
            }

            w.WriteEndArray();
            return;
        }

        w.WriteStartObject();
        foreach (var pair in table.Pairs)
        {
            w.WritePropertyName(pair.Key.CastToString() ?? "");
            Write(w, pair.Value, depth + 1);
        }

        w.WriteEndObject();
    }
}
