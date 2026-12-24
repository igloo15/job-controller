# Changelog

## Unreleased — rewrite

The project was redesigned. The previous in-process, cron-scheduled Quartz library is gone (see git history).

- New **job executor** container: polls a controller, runs git-hosted tasks (python/node/dotnet/bash/command) and AI prompts (OpenCode) in parallel.
- New **JobController** control-plane library: job queue, tag-aware load balancing, executor registry, management API.
- New shared `JobController.Contracts` package.
- Executor: `appsettings.json` with documented defaults, startup validation of the options, logging through `Microsoft.Extensions.Logging` in the client, runner, handlers and process runner, and a cancellable polling/drain loop.
- Executor: `ProcessRunner` reads output with awaited stream readers instead of event handlers and a lock; elapsed time is measured with `Stopwatch.GetTimestamp`/`GetElapsedTime`.
- Code style: primary constructors everywhere, one public type per executor file, no silently swallowed exceptions.
- Restructured into folders with matching namespaces (one type per file); `using` directives that are not needed are a build warning (IDE0005).
