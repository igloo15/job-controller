# JobController

A .NET library for ASP.NET applications that turns a **git repository of scripts into a scheduled job system**.

Your app points JobController at a git repository. Each task is a folder holding a `task.yaml` (schedule and settings) and a script in **C#, Python, Lua or JavaScript/TypeScript**. The library loads the tasks, runs them on their schedules, and exposes an API to see the schedule, the task definitions, and what is running right now.

> **Status: scaffolding.** The public API, configuration, task schema and docs are defined. Everything described below is implemented and covered by an end-to-end test that runs the example tasks in all five languages from a real git repository. Not yet done: persistent run history, a distributed lock for multi-node deployments, and a pre-built HTTP/dashboard layer (see [CHANGELOG.md](CHANGELOG.md)). See [CHANGELOG.md](CHANGELOG.md).

## Quick start

```bash
dotnet add package JobController
```

```csharp
builder.Services.AddQuartz();                 // you probably have this already
builder.Services.AddQuartzHostedService();
builder.Services.AddJobController(o =>
{
    o.Repository.Url = "https://github.com/acme/tasks.git";
    o.Repository.Credentials = new GitCredentials { Username = "x-access-token", Password = token };
});

app.MapGet("/jobs", (IJobController jobs) => jobs.GetStatuses());
```

A task in the tasks repository (`tasks/nightly-cleanup/`):

```yaml
# task.yaml
schemaVersion: 1
name: Nightly cleanup
schedule:
  cron: "0 0 2 * * ?"
script:
  language: csharp
  file: main.csx
```

```csharp
// main.csx
ctx.Log.Info("cleaning up");
return new { removed = 0 };
```

## Features

- Tasks live in git: review, version and roll back jobs like code
- Hot reload: changes are picked up on the next sync without restarting the host
- Cron (with time zones) or fixed interval schedules, timeouts, retry with backoff, overlap protection
- Pluggable script executors per language: C#, JavaScript and Lua run in-process; Python and TypeScript run as child processes that are killed on timeout
- API for the overall schedule, task definitions, running tasks, status and history

## Built on

| Concern | Library |
|---|---|
| Scheduling | [Quartz.NET](https://www.quartz-scheduler.net/), on your application's existing scheduler |
| Git | [LibGit2Sharp](https://github.com/libgit2/libgit2sharp) |
| YAML / validation | [YamlDotNet](https://github.com/aaubry/YamlDotNet), [JsonSchema.Net](https://github.com/json-everything/json-everything) |
| C# scripts | Roslyn scripting (`Microsoft.CodeAnalysis.CSharp.Scripting`) |
| JavaScript | [Jint](https://github.com/sebastienros/jint) (in-process, sandboxed) |
| Lua | [MoonSharp](https://www.moonsharp.org/) |
| Python | `python` subprocess |
| TypeScript | `node` subprocess (default) or `bun` |

## Try it

```bash
docker compose up --build   # sample host + git server + Python + Node, then open http://localhost:8080
```

See [samples/](samples/README.md): a working ASP.NET host with a dashboard, and a git server you can push task changes to while it runs.

## Documentation

See [docs/](docs/README.md): [architecture](docs/architecture.md), [task repository layout](docs/task-repository.md), [`task.yaml` schema](docs/task-schema.md), [writing scripts](docs/scripting.md), [host API](docs/host-api.md), and an [example tasks repo](docs/examples/).

## Security

Tasks are executable code running with the host's permissions. Only use repositories you trust. See [scripting.md](docs/scripting.md#security).

## Building

Requires the .NET SDK (targets `net10.0`).

```bash
dotnet build
dotnet test
```

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).

## License

MIT. See [LICENSE](LICENSE).
