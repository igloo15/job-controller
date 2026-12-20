# Architecture

```
 ASP.NET host app
   AddJobController(options)
        │
        ▼
 ┌─────────────────────────── JobController ───────────────────────────┐
 │  Sync loop (hosted service, every SyncInterval)                      │
 │    ITaskRepositorySource ──► ITaskDefinitionLoader ──► task set      │
 │      (LibGit2Sharp)            (YamlDotNet + JsonSchema.Net)         │
 │                                         │ diff vs. previous set      │
 │                                         ▼                            │
 │                              Quartz.NET scheduler                    │
 │                                         │ trigger fires              │
 │                                         ▼                            │
 │   run gate (overlap, MaxConcurrentRuns) ► IScriptExecutor (by lang)  │
 │                                         │                            │
 │                                         ▼                            │
 │                                   InMemoryRunStore                   │
 │                                                                      │
 │  IJobController  ◄── tasks, schedule, running, status, history       │
 └──────────────────────────────────────────────────────────────────────┘
```

## Components

| Component | Responsibility | Default implementation |
|---|---|---|
| `ITaskRepositorySource` | Clone/fetch the repo, expose a checked-out commit | LibGit2Sharp |
| `ITaskDefinitionLoader` | Find task folders, parse and validate `task.yaml`, check the script exists | YamlDotNet + JsonSchema.Net |
| Scheduler | Maintain one job/trigger per enabled task in the host's Quartz scheduler | Quartz.NET (host-owned) |
| Task runner | Overlap, concurrency, timeout, retry, cancel, run bookkeeping | Built in |
| `IScriptExecutor` | Run one script in one or more languages | Roslyn (C#), Jint (JS), MoonSharp (Lua), `python` subprocess, `node`/`bun` subprocess (TS) |
| Run store | Active runs and bounded per-task history | In-memory |
| `IJobController` | Read-only public API plus trigger/cancel/refresh | — |

## Quartz integration

JobController does **not** run its own scheduler and never registers Quartz. It uses the **host application's** Quartz.NET scheduler (`ISchedulerFactory`, optionally a named scheduler via `SchedulerName`):

- Each enabled task becomes one job plus one trigger in the `JobController` job group, identified by the task id. Nothing outside that group is ever read, changed or deleted.
- All jobs are the same internal `ScriptJob`, constructed through the host's Quartz DI job factory (`AddQuartz` sets this up).
- When a trigger fires, `ScriptJob` only **hands the firing to the library's runner and returns immediately**. Scripts therefore never occupy one of the host's Quartz worker threads, so a slow task cannot starve the host's own jobs. Concurrency, timeouts, retries and overlap are enforced by the runner (see below), not by Quartz.
- Misfires: cron triggers skip missed firings (`DoNothing`); interval triggers resume with the next scheduled time (`NextWithRemainingCount`).
- With a persistent or clustered job store, jobs live in the host's database. On first sync the library deletes any `JobController` group job that no longer matches a task, so removed tasks do not linger after a restart. Every node syncs the same repository and converges on the same job set.
- If an incremental update to Quartz fails, the next sync rebuilds the whole `JobController` group even when the repository has not changed.

Requirements on the host: `services.AddQuartz()` (and `AddQuartzHostedService()` so the scheduler starts). If Quartz is not registered, a sync fails with an explicit message and the error is visible in `IJobController.GetSyncStatus()`.

## Sync and reconcile

1. Fetch the configured branch. If the commit is unchanged, stop.
2. Load every task folder at the new commit. If a folder fails validation and an earlier version of that task was loaded, **the earlier version keeps running** and the errors appear in its `ValidationErrors`, so a bad push cannot silently stop a job. A folder that never had a valid version is listed with state `Invalid`.
3. Diff by task id using the content hash: add new, replace changed, remove deleted. Unchanged tasks keep their existing trigger, so the schedule does not shift on unrelated commits. A reload never cancels a run in progress; the run keeps its definition, and its script file is read at the start of each attempt.
4. Tasks with `runOnStartup: true` run once when first added (including at every process start).
5. If the repository cannot be fetched, or the tasks folder is missing, the previously loaded tasks stay active and the failure is reported by `GetSyncStatus()`.

The "keep the last good version" safety net lives in memory: after a process restart, a task whose newest commit is invalid has no earlier version to fall back on and shows as `Invalid` until it is fixed.

The first sync happens in the background when the host starts, so a slow clone never blocks application startup.

## Execution rules

- **Overlap:** by default a firing is skipped (and logged) when the previous run of the same task is still active (`execution.allowOverlap`). A manual trigger in that situation is rejected with an exception.
- **Concurrency:** a global semaphore bounds simultaneous runs (`MaxConcurrentRuns`). Runs waiting for a slot show as `Pending`.
- **Timeout/cancel:** every run gets a `CancellationToken` linked to `execution.timeout` and `IJobController.Cancel`. In-process executors cancel cooperatively (Jint and MoonSharp are interrupted by constraint/hook, Roslyn scripts receive the token); the Python and TypeScript executors kill the process tree.
- **Retry:** `execution.retry` re-runs a failed or timed-out attempt with optional exponential backoff. All attempts belong to one run (same run id, `Attempt` counts up). A cancelled run is never retried.
- **Shutdown:** when the host stops, in-flight runs are cancelled (status `Cancelled`) and awaited within the host's shutdown timeout.

## Extension points

- Register your own `IScriptExecutor` to add a language or replace a default (the last registration for a language wins).
- Pre-register `ITaskRepositorySource` or `ITaskDefinitionLoader` before `AddJobController` to replace them (`TryAdd` semantics), for example to read tasks from a non-git source or to add a persistent run store.

## Isolation caveat

In-process executors (C#, JavaScript, Lua) run inside the host process. C# scripts in particular have full access to the host. The tasks repository must therefore be treated as **trusted code**. See [scripting.md](scripting.md#security).
