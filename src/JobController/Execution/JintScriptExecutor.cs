using JobController.Abstractions;
using JobController.Models;
using Acornima;
using Jint;
using Jint.Native;
using Jint.Native.Json;
using Jint.Runtime;
using Microsoft.Extensions.Logging;

namespace JobController.Execution;

/// <summary>
/// JavaScript via Jint, in-process. The script defines <c>function main(ctx)</c>. Jint is an interpreter with no I/O of its own:
/// no <c>require</c>, <c>fs</c> or <c>fetch</c>, and no CLR access. Cancellation, memory and recursion are enforced by the engine.
/// </summary>
internal sealed class JavaScriptScriptExecutor(ILoggerFactory loggers) : IScriptExecutor
{
    private const long MemoryLimitBytes = 128L * 1024 * 1024;
    private const int RecursionLimit = 500;

    private const string Prelude = """
        var console = (function (logFn) {
          function fmt(args) { return Array.prototype.map.call(args, function (a) { return typeof a === 'string' ? a : JSON.stringify(a); }).join(' '); }
          return {
            log: function () { logFn('info', fmt(arguments)); },
            info: function () { logFn('info', fmt(arguments)); },
            debug: function () { logFn('debug', fmt(arguments)); },
            warn: function () { logFn('warn', fmt(arguments)); },
            error: function () { logFn('error', fmt(arguments)); }
          };
        })(__log);
        var __makeContext = function (raw) {
          var c = JSON.parse(raw);
          c.log = {
            debug: function (m) { __log('debug', String(m)); },
            info: function (m) { __log('info', String(m)); },
            warn: function (m) { __log('warn', String(m)); },
            error: function (m) { __log('error', String(m)); }
          };
          return c;
        };
        """;

    public IReadOnlyCollection<ScriptLanguage> Languages { get; } = [ScriptLanguage.JavaScript];

    public async Task<ScriptResult> ExecuteAsync(ScriptExecutionContext context, CancellationToken cancellationToken)
    {
        var code = await File.ReadAllTextAsync(context.ScriptPath, cancellationToken).ConfigureAwait(false);
        var log = ScriptSupport.CreateLog(loggers, context);
        var raw = ScriptSupport.ContextJson(context);

        return await Task.Run(() => Run(code, context.ScriptPath, raw, log, cancellationToken), CancellationToken.None)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static ScriptResult Run(string code, string path, string contextJson, Scripting.ScriptLog log, CancellationToken ct)
    {
        try
        {
            using var engine = new Engine(o =>
            {
                o.CancellationToken(ct);
                o.LimitMemory(MemoryLimitBytes);
                o.LimitRecursion(RecursionLimit);
            });

            engine.SetValue("__log", new Action<string, string>((level, message) => log.Write(ToLevel(level), message)));
            engine.Execute(Prelude);
            engine.Execute(code, path);

            var main = engine.GetValue("main");
            if (main.IsUndefined() || main is not Jint.Native.Function.Function)
            {
                throw new ScriptException("The script must define a function main(ctx).");
            }

            var ctx = engine.Invoke("__makeContext", contextJson);
            var result = engine.Invoke(main, JsValue.Undefined, [ctx]).UnwrapIfPromise(ct);

            if (result.IsUndefined() || result.IsNull())
            {
                return new ScriptResult();
            }

            var json = new JsonSerializer(engine).Serialize(result);
            return new ScriptResult(json.IsUndefined() ? null : json.AsString());
        }
        catch (ExecutionCanceledException)
        {
            throw new OperationCanceledException(ct);
        }
        catch (JavaScriptException ex)
        {
            throw new ScriptException($"JavaScript error: {ex.Message}", ex);
        }
        catch (ParseErrorException ex)
        {
            throw new ScriptException($"JavaScript syntax error: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is JintException or MemoryLimitExceededException or RecursionDepthOverflowException)
        {
            throw new ScriptException($"JavaScript execution failed: {ex.Message}", ex);
        }
    }

    private static LogLevel ToLevel(string level) => level switch
    {
        "debug" => LogLevel.Debug,
        "warn" => LogLevel.Warning,
        "error" => LogLevel.Error,
        _ => LogLevel.Information,
    };
}
