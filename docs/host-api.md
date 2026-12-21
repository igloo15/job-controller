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
| `StatePath` | `<LocalPath>/../state` or temp | Where the run database and task snapshots live. Put it on a persistent volume |
| `History.Mode` | `Sqlite` | `Sqlite` (EF Core) or `Memory` |
| `History.RetainFor` | 30 days | Runs older than this are purged |
| `History.MaxRunsPerTask` | 1000 | Per-task cap on stored runs |
| `History.MaxLogLinesPerRun` | 1000 | Most recent log lines kept per run |
| `CSharp.Isolation` | `InProcess` | `InProcess` (Roslyn in the host) or `Process` (separate worker) |
| `CSharp.Executable` | `dotnet` | Used to start the worker when `Isolation = Process` |
| `Webhook.Secret` | none | Required by `MapJobControllerWebhook` |
| `Secrets:<NAME>` | none | Values for task `secrets:`; only this section is visible to tasks |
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
| `GetRun(runId)` / `GetRunLogsAsync(runId)` | One run, and its captured log lines (live while it runs, stored afterwards) |
| `PauseAsync(id)` / `ResumeAsync(id)` | Stop/restart a task's schedule (persisted). Manual triggers still work while paused |
| `RequestRefresh()` | Ask for a sync without waiting (what the webhook uses) |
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

### Storing history in your own EF Core database

By default run history, logs and pause state live in a private SQLite file under `StatePath`, which never touches your database. If your app already uses EF Core you can store them in your own database instead (any provider EF supports):

```csharp
// 1. Put the tables in your model
public class AppDbContext(DbContextOptions<AppDbContext> o) : DbContext(o)
{
    protected override void OnModelCreating(ModelBuilder b)
        => b.ApplyJobControllerModel(schema: null, tablePrefix: "JobController_");
}

// 2. Register a context FACTORY (the library uses short-lived contexts, never your scoped one) and opt in
builder.Services.AddDbContextFactory<AppDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.AddJobController(builder.Configuration);
builder.Services.AddJobControllerHistory<AppDbContext>();   // before or after AddJobController
```

```bash
# 3. You own the schema: add and apply a migration
dotnet ef migrations add AddJobController
dotnet ef database update
```

The library never creates or alters tables in your database; if the tables are missing it fails at startup with a message saying so. Task snapshots stay on disk under `StatePath` either way (they are files, so that folder still wants a persistent volume). Timestamps are stored as UTC ticks (`bigint`) so ordering and purging behave identically on every provider. Only SQLite is covered by the library's own tests.

### Push webhook

```csharp
app.MapJobControllerWebhook("/hooks/git"); // needs JobController:Webhook:Secret, otherwise it throws at startup
```

Configure your git host to POST pushes there: GitHub (content type JSON, secret = `Webhook:Secret`, signature header `X-Hub-Signature-256`) or GitLab (secret token, header `X-Gitlab-Token`). Pushes to other branches are ignored; a valid push answers `202` and the sync runs in the background. Keep `SyncInterval` as a safety net.

### Listeners, secrets and telemetry

```csharp
builder.Services.AddSingleton<IRunListener, MyListener>();      // alerts, audit, chat notifications
builder.Services.AddSingleton<ISecretProvider, VaultSecrets>(); // replace the configuration-based default

builder.Services.AddOpenTelemetry()
    .WithMetrics(m => m.AddMeter(JobControllerTelemetry.Name))
    .WithTracing(t => t.AddSource(JobControllerTelemetry.Name));
```

## Replacing pieces

```csharp
builder.Services.AddSingleton<IScriptExecutor, MyNodeTypeScriptExecutor>(); // before or after AddJobController; last wins per language
```
