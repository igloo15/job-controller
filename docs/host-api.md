# Using the library in your application

## Install and register

```bash
dotnet add package JobController
```

JobController schedules onto **your application's Quartz.NET scheduler**, so Quartz must be registered (you most likely already have this):

```csharp
builder.Services.AddQuartz();
builder.Services.AddQuartzHostedService(o => o.WaitForJobsToComplete = true);

builder.Services.AddJobController(o =>
{
    o.Repository.Url = "https://github.com/acme/tasks.git";
    o.Repository.Branch = "main";
    o.Repository.Credentials = new GitCredentials
    {
        Username = "x-access-token",
        Password = builder.Configuration["Tasks:Token"],
    };
    o.TasksPath = "tasks";
    o.SyncInterval = TimeSpan.FromMinutes(2);
});
```

Or from configuration (`appsettings.json`):

```json
{
  "JobController": {
    "Repository": { "Url": "https://github.com/acme/tasks.git", "Branch": "main",
                    "Credentials": { "Username": "x-access-token", "Password": "<from user-secrets or env>" } },
    "TasksPath": "tasks",
    "SyncInterval": "00:02:00",
    "MaxConcurrentRuns": 4,
    "Python": { "Executable": "/opt/venv/bin/python" },
    "TypeScript": { "Executable": "node" }
  }
}
```

```csharp
builder.Services.AddJobController(builder.Configuration);
```

Never commit credentials. Use user-secrets, environment variables or a secret store.

### Options

| Option | Default | Purpose |
|---|---|---|
| `Repository.Url` | required | HTTPS clone URL (SSH is not supported) |
| `Repository.Branch` | `main` | Branch to track |
| `Repository.Credentials` | none | `Username`/`Password` (password or personal access token) |
| `TasksPath` | `tasks` | Folder in the repo holding task folders |
| `SyncInterval` | 1 min | Fetch/reload period; `00:00:00` disables polling |
| `LocalPath` | temp folder | Where the clone lives |
| `SchedulerName` | default scheduler | Name of the Quartz scheduler to use when the host has several |
| `MaxConcurrentRuns` | CPU count | Global concurrency cap, independent of Quartz's own thread pool |
| `RunHistoryPerTask` | 50 | Completed runs kept in memory per task |
| `Python.Executable` | `python3` | Interpreter for Python tasks |
| `TypeScript.Executable` | `node` | Runtime for TypeScript tasks: `node` or `bun` |
| `TypeScript.Arguments` | none | Extra runtime arguments |

## The API: `IJobController`

| Method | Returns |
|---|---|
| `GetTasks()` / `GetTask(id)` | Task definitions |
| `GetSchedule(windowStart, windowEnd, maxOccurrences = 10000)` | The earliest planned firings in the window, ordered by time (`ScheduledOccurrence`) |
| `GetSyncStatus()` | Last sync attempt/success, loaded revision and last error, for health checks |
| `GetStatus(id)` / `GetStatuses()` | `TaskStatusInfo`: state, current run, last run, next fire time, validation errors |
| `GetRunningTasks()` | Active `TaskRun`s |
| `GetHistory(id, limit)` | Recent runs, newest first |
| `TriggerAsync(id)` | Start now, returns the run id. Throws `KeyNotFoundException` (unknown), `InvalidOperationException` (disabled, already running without overlap, or shutting down) |
| `Cancel(runId)` | Cancel an active run |
| `RefreshAsync()` | Sync the repo immediately |

Example minimal API:

```csharp
app.MapGet("/jobs", (IJobController jobs) => jobs.GetStatuses());
app.MapGet("/jobs/schedule", (IJobController jobs) =>
    jobs.GetSchedule(DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddDays(1)));
app.MapGet("/jobs/running", (IJobController jobs) => jobs.GetRunningTasks());
```

Health check example:

```csharp
app.MapGet("/health/jobs", (IJobController jobs) =>
    jobs.GetSyncStatus() is { LastSuccess: not null, LastError: null } ? Results.Ok() : Results.StatusCode(503));
```

The library does not map HTTP endpoints itself, so you control routing and authorization.

## Replacing pieces

```csharp
builder.Services.AddSingleton<IScriptExecutor, MyNodeTypeScriptExecutor>(); // before or after AddJobController; last wins per language
```
