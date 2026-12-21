# Writing task scripts

Every run receives a **context** (`ctx`) and may return a value. A run **succeeds** when the script finishes normally and **fails** when it throws or (Python/TypeScript) its process exits non-zero. A run that was cancelled or timed out is never reported as succeeded, even if the script noticed and returned cleanly.

## Context

| Member | C# | JavaScript, Lua | Python, TypeScript |
|---|---|---|---|
| Task id | `ctx.TaskId` | `ctx.taskId` | `ctx.taskId` |
| Run id | `ctx.RunId` (Guid) | `ctx.runId` (string) | `ctx.runId` |
| Attempt (starts at 1) | `ctx.Attempt` | `ctx.attempt` | `ctx.attempt` |
| Trigger: `schedule`, `startup` or `manual` | `ctx.Trigger` | `ctx.trigger` | `ctx.trigger` |
| Parameters from `task.yaml` | `ctx.Parameters["key"]` | `ctx.parameters.key` | `ctx.parameters["key"]` / `ctx.parameters.key` |
| Logging | `ctx.Log.Info(...)` | `ctx.log.info(...)` | `ctx.log.info(...)` |
| Secrets requested in `task.yaml` | `ctx.Secrets["NAME"]` | `ctx.secrets.NAME` | `ctx.secrets["NAME"]` |
| Cancellation | `ctx.CancellationToken`, `ctx.IsCancelled` | enforced by the engine | process is killed |

Log levels: `debug`, `info`, `warn`, `error` (C#: `Debug`, `Info`, `Warn`, `Error`). Messages go to the host's `ILogger` with the category `JobController.Scripts.<taskId>`.

Parameter values keep their YAML types. In C# numbers are `long` or `double`, maps are `Dictionary<string, object?>` and lists are `List<object?>`; use `Convert.ToInt32(...)` and friends.

Everything a script logs (plus `print`/`console.*` output of child processes) is stored with the run and available from `GetRunLogsAsync`. Only the most recent lines are kept (`History.MaxLogLinesPerRun`). Secret values are replaced by `***` in logs, output and errors, so they stay out of history even when a script prints them.

The **return value** is serialised to JSON and stored as the run's `Output`. Returning nothing gives a `null` output.

## Per language

| Language | Executor | File | Entry point |
|---|---|---|---|
| C# | Roslyn scripting (in-process) | `.csx` | Top-level statements; `ctx` is a global; `return x;` |
| JavaScript | Jint (in-process) | `.js` / `.mjs` | `function main(ctx) { ... }` (global function; may be `async`) |
| Lua | MoonSharp (in-process) | `.lua` | `function main(ctx) ... end` |
| Python | `python` subprocess | `.py` | `def main(ctx): ...` (may be `async def`) |
| TypeScript | `node` (default) or `bun` subprocess | `.ts` | `export function main(ctx) { ... }` (may be `async`) |

### C#

```csharp
// main.csx
var days = Convert.ToInt32(ctx.Parameters["retentionDays"]);
ctx.Log.Info($"Removing sessions older than {days} days");
await Task.Delay(100, ctx.CancellationToken);
return new { removed = 0 };
```

Pre-imported namespaces: `System`, `System.IO`, `System.Linq`, `System.Collections.Generic`, `System.Text`, `System.Text.Json`, `System.Text.RegularExpressions`, `System.Net.Http`, `System.Threading`, `System.Threading.Tasks`. Use `#load "helpers.csx"` to include a sibling file. The compiled script is cached and recompiled only when the file changes.

C# runs inside the host process and cannot be aborted: a script that ignores `ctx.CancellationToken` is *abandoned* on timeout or cancel (the run ends, the thread keeps spinning until the script finishes). Check `ctx.IsCancelled` in long loops.

### JavaScript (Jint)

```js
function main(ctx) {
  ctx.log.info('attempt ' + ctx.attempt);
  console.log('console.* is routed to the log too');
  return { ok: true };
}
```

Jint is an ECMAScript interpreter, not Node: no `require`, `import`, `fs`, `fetch` or timers, and no access to .NET types. Execution is bounded by the run's timeout, a 128 MB memory limit and a recursion limit. Use TypeScript (Node/Bun) when you need npm packages or I/O.

### Lua (MoonSharp)

```lua
function main(ctx)
  ctx.log.info("hello from " .. ctx.taskId)
  return { ok = true, items = { 1, 2, 3 } }
end
```

Lua 5.2 semantics, soft-sandboxed: there is no `io`, `require`, `dofile` or `loadfile`, and `os` only offers time functions (no `execute`, `remove`, `getenv`, `exit`). `print` is routed to the log. A table with keys `1..n` is returned as a JSON array, any other table as an object. Cancellation and timeouts interrupt even a tight `while true do end` loop.

### Python

```python
def main(ctx):
    ctx.log.info(f"retention={ctx.parameters['retentionDays']}")
    print("print() output goes to the log")
    return {"ok": True}
```

The script runs as a module with its folder on `sys.path`, so `import helpers` finds a sibling `helpers.py`. Dependencies (pip packages) are the host's responsibility: point `JobController:Python:Executable` at a virtualenv's interpreter.

### TypeScript (Node or Bun)

```ts
export async function main(ctx: { parameters: { regions: string[] }; log: { info(m: string): void } }) {
  for (const region of ctx.parameters.regions) ctx.log.info(`warming ${region}`);
  return { warmed: ctx.parameters.regions };
}
```

Runs on **Node 22.6+** (types are stripped natively; older 22.x builds need `TypeScript.Arguments = ["--experimental-strip-types"]`) or **Bun**. Choose the runtime with `JobController:TypeScript:Executable` (`node` is the default). The runtime is never auto-detected, so behaviour is identical on every machine. Type stripping does not support TypeScript-only runtime constructs (`enum`, `namespace`, parameter properties); use `const` objects or unions, or run Bun. `console.*` is routed to the log. npm packages must be resolvable from the task folder or the host's global path.

## Process contract (Python and TypeScript)

Both run through a small bootstrap shim embedded in the library, started in the task folder, so you can wrap or replace the runtime without touching tasks.

- **stdin:** one JSON document `{ taskId, runId, attempt, trigger, parameters, script }`.
- **stdout:** reserved for the result. The shim writes `{"output": <value>}` as the final line. `print()` and `console.*` are redirected to stderr, so they can never corrupt the result.
- **stderr:** each line is forwarded to the logger. A `DEBUG:`, `INFO:`, `WARN:` or `ERROR:` prefix selects the level; other lines (such as tracebacks) are logged as information.
- **exit code:** non-zero means failure; the last 20 stderr lines become the run error.
- **cancel/timeout:** the whole process tree is killed.
- **limits:** more than 4 million characters of output fails the run.
- If the interpreter cannot be started the error names the option to set (for example `JobController:Python:Executable`).

## C# in a separate process

With `JobController:CSharp:Isolation = Process` every C# run starts the `JobController.ScriptHost` worker (`dotnet JobController.ScriptHost.dll`), which compiles and runs the script with the same `ctx` API and talks the same JSON contract as the Python and TypeScript shims. A crashing, leaking or hung script then cannot take down the host, and cancellation kills the process tree. The cost is process start and compile time on every run (no compile cache). The worker is copied to `scripthost/` beside the library and included in the NuGet package.

## Replacing an executor

Register your own `IScriptExecutor` for a language; the last registration for a language wins. For example, to run Lua through a native interpreter or add a language, implement `IScriptExecutor.Languages` and `ExecuteAsync`.

## Security

Tasks are code that runs with the host's permissions. C# scripts have full access to the host process, and Python and TypeScript run as child processes with the host's operating-system permissions. Jint and MoonSharp are sandboxed from the file system and network, but all engines can consume CPU. Only point the library at repositories you trust and protect the tracked branch with review rules. Repository credentials live in options and are never passed to scripts.
