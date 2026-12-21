# Changelog

All notable changes are documented here. Format based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/); versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Changed
- **Breaking:** `execution.allowOverlap` is replaced by `execution.overlap: skip | allow | queue | replace` (default `skip`).
- Tasks run from immutable snapshots of their folder (hash covers every file), so the last-good fallback is complete and survives restarts, and a git reset cannot change a running script.

### Added
- `AddJobControllerHistory<TDbContext>()` and `ModelBuilder.ApplyJobControllerModel()`: store run history in the host's own EF Core database (host owns the migration; the library uses `IDbContextFactory<TDbContext>`). The default private SQLite store is unchanged, but its tables are now named `JobController_*`.
- Persistent run history, run logs and pause state (EF Core + SQLite, `History.*`, `StatePath`); `IRunHistoryStore` to replace it.
- Per-run log capture with a bounded buffer: `GetRunLogsAsync`, `GetRun`.
- Task secrets: `secrets:` in `task.yaml`, `ctx.secrets`, `ISecretProvider` (default: `JobController:Secrets`), masking in logs/output/errors.
- Task controls: `PauseAsync`/`ResumeAsync` (persisted), overlap policies, `execution.warnAfter`.
- Observability: `IRunListener`, `Meter` and `ActivitySource` named `JobController`.
- Push-triggered sync: `MapJobControllerWebhook` (GitHub HMAC / GitLab token) and `RequestRefresh()`.
- Out-of-process C# execution (`CSharp:Isolation = Process`) via `JobController.ScriptHost`.
- `jobcontroller` CLI tool (`validate`, `list`; text/json/github output) and `TaskRepositoryValidator` API for CI.
- Tests: persistence, overlap policies, secrets, webhook, validator, snapshots, a soak test and an out-of-process C# test.
- Project scaffolding: solution, `JobController` library (`net10.0`), xUnit v3 test project, central package management.
- Public API surface: `IJobController`, `ITaskRepositorySource`, `ITaskDefinitionLoader`, `IScriptExecutor`, models and `JobControllerOptions`.
- `AddJobController` DI extensions with options validation.
- Task repository layout and `task.yaml` schema (v1) with JSON Schema, docs and example tasks.
- TypeScript runs in a `node` subprocess by default, with `bun` selectable via `TypeScript.Executable`.
- Git sync (`LibGit2RepositorySource`): clone on first use, then fetch and hard-reset to `origin/<branch>`; follows force-pushes, discards local changes, recovers from a corrupt clone folder, HTTPS username/token auth, cancellable.
- Task loader (`YamlTaskDefinitionLoader`): parses `task.yaml`, validates against the embedded JSON Schema plus semantic rules (cron, time zone, durations, script path/extension, duplicate ids), computes a content hash per task. Invalid tasks are reported per folder and never block the others.
- Tests for both, including a check that every task in `docs/examples` is valid.
- Quartz integration on the **host's** scheduler (`ISchedulerFactory`): one job/trigger per task in a dedicated `JobController` group, orphan cleanup for persistent stores, optional `SchedulerName`. Firings are handed to the library's runner so scripts never occupy host Quartz threads.
- Task runner: overlap protection, global concurrency limit, per-run timeout, retry with backoff, cancellation, graceful shutdown, in-memory run history.
- Registry and sync pipeline: change detection by content hash, last-good version kept when a push breaks a task, `runOnStartup`, background first sync, `IJobController.GetSyncStatus()`.
- `IJobController.GetSchedule` takes `maxOccurrences` (default 10,000).
- Integration tests against a real Quartz host.
- Script executors for all five languages, with a shared `ctx` (task id, run id, attempt, trigger, parameters, logging, cancellation):
  - C# (Roslyn, compiled script cached per task and recompiled on change, `#load` support).
  - JavaScript (Jint; cancellation, 128 MB memory and recursion limits; async `main` supported).
  - Lua (MoonSharp, soft sandbox; coroutine-based so cancellation interrupts tight loops).
  - Python and TypeScript (child process with a JSON stdin/stdout contract, killed as a tree on cancel; `print`/`console.*` routed to the log; Node by default, Bun selectable).
- `ScriptContext` and `ScriptLog` are public: they are the API surface seen by C# scripts.
- A `cache-warmer` TypeScript example task.
- End-to-end test: a real git repository of the example tasks, loaded and run in all five languages on a Quartz host.

- `samples/JobController.Sample`: an ASP.NET host that uses the library (alongside its own Quartz job), exposes `IJobController` as `/api` endpoints and a live dashboard, and seeds a local git repository from the examples when none is configured.
- `docker-compose.yml`, `docker/app.Dockerfile`, `docker/git-server.Dockerfile`: the sample on an image with Python and Node, plus a git server seeded with the example tasks that accepts pushes (local testing only).

### Fixed
- A run whose script noticed cancellation and returned normally was recorded as `Succeeded`; it is now `Cancelled` or `TimedOut`.

### Notes
- Removed the `retry` run trigger: retries are attempts of the same run.
- The library depends on `Quartz` (core) only; the host supplies `Quartz.Extensions.Hosting`.
- SSH remotes are not supported: the LibGit2Sharp NuGet package ships without SSH. Use HTTPS with a token.

### Open decisions
- Persistent run history (currently in-memory only).
