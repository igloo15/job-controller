# JobController

An all-purpose **job executor container** plus a **C# control plane library** to drive it — in the spirit of GitLab CI runners.

- **Job executor** (`docker/executor.Dockerfile`): an ASP.NET app in a container with .NET, Python, Node, Lua and bash installed. It *polls* a controller URL, reporting its status, and runs whatever jobs it is handed — several in parallel — streaming logs and results back.
- **Controller library** (`JobController` NuGet package): add it to any ASP.NET project to queue jobs, load balance them across all connected executors, and query job and executor status.

```
 your ASP.NET app + JobController            job executor containers (1..n)
┌───────────────────────────────┐  poll    ┌──────────────────────────────┐
│ IJobController                │◄─────────│ status, free capacity        │
│  SubmitAsync / GetJobAsync …  │─────────►│ jobs to run / jobs to cancel │
│ queue + load balancer         │◄─────────│ logs, results                │
└───────────────────────────────┘          └──────────────────────────────┘
```

Executors always connect *out* to the controller, so they work behind NAT/firewalls and can be scaled by simply starting more containers.

## Job types

| Kind | What the executor does | Result |
| --- | --- | --- |
| `Task` | Clones a git repo (`url` + optional `ref`), reads `<path>/task.yaml`, runs the script (python, node, dotnet, bash, lua or any command). | exit code + stdout |
| `Ai` | Clones a git repo and runs your prompt against it with the [OpenCode](https://opencode.ai) CLI (`opencode run --format json`), optionally through a LiteLLM service. The prompt defines the JSON schema of the answer. | one parsed JSON response per prompt (several prompts per job, each retried on failure or invalid JSON) + a git diff per prompt |

A task folder in your repository:

```yaml
# tasks/sync-prices/task.yaml
name: Sync prices
runtime: python          # python | node | dotnet | bash | lua | command
entry: main.py           # script file (for `command`: a shell command line)
args: [--full]
env: { REGION: eu }
setup:                   # optional, run first
  - pip install -r requirements.txt
timeoutSeconds: 600
```

See [docs/task-format.md](docs/task-format.md). Jobs also receive context about themselves — start time, executor, trigger, your metadata, commit and more — as env vars, a JSON/Lua file and a Python/Node helper, and AI prompts can embed it as `{{started_date}}`-style placeholders: [docs/context.md](docs/context.md).

## Quick start

```bash
mkdir secrets && printf 'dev-registration-token' > secrets/registration_token && printf 'sk-…' > secrets/litellm_api_key
docker compose up --build        # sample controller + web UI on :8080, two executors, a sample git server
```

Open <http://localhost:8080> for the web UI: executors and their load, all jobs with state/logs/results, cancel buttons, and a form plus one-click buttons (bash, python, node, lua, dotnet, slow, fail, and a "burst ×6" to watch load balancing) that run the sample tasks in `samples/tasks`. The AI kind needs a LiteLLM service (`LITELLM_URL`, `LITELLM_MODEL`).

Submit work through the sample controller's API:

```bash
# run a task from a repository
curl -X POST localhost:8080/api/jobs -H 'content-type: application/json' -d '{
  "kind": "Task",
  "repository": { "url": "https://github.com/acme/tasks.git", "ref": "main" },
  "task": { "path": "tasks/sync-prices" }
}'

# ask the AI to look at a repository
curl -X POST localhost:8080/api/jobs -H 'content-type: application/json' -d '{
  "kind": "Ai",
  "repository": { "url": "https://github.com/acme/app.git" },
  "ai": { "prompt": "Summarise the architecture and list the riskiest modules.", "model": "anthropic/claude-sonnet-4-5" },
  "tags": ["ai"]
}'

curl localhost:8080/api/jobs/<id>          # status + result
curl localhost:8080/api/jobs/<id>/logs     # log lines
curl localhost:8080/api/executors          # executor status
```

## Using the library

```bash
dotnet add package JobController
```

```csharp
builder.Services.AddJobController(o => o.RegistrationToken = builder.Configuration["Executors:Token"]);

app.MapJobControllerExecutorEndpoints("/executor-api");        // what executors call
app.MapJobControllerApi("/api").RequireAuthorization();         // optional management API

// anywhere in your code:
app.MapPost("/review", async (IJobController jobs) =>
{
    var job = await jobs.SubmitAsync(new JobSubmission
    {
        Kind = JobKind.Ai,
        Repository = new RepositorySpec { Url = "https://github.com/acme/app.git", Token = pat },
        Ai = new AiSpec { Prompt = "Review the last commit for bugs." },
        Tags = ["ai"],
        Secrets = { ["ANTHROPIC_API_KEY"] = key },   // injected as env, redacted from logs
    });
    var done = await jobs.WaitForCompletionAsync(job.Id);
    return done.Result?.Output;
});
```

`IJobController` also offers `GetJobAsync`, `ListJobsAsync`, `GetLogsAsync`, `CancelAsync`, `GetExecutorsAsync` and `GetExecutorAsync`. Replace `IJobStore` (persistence; default in-memory) or `ILoadBalancer` in DI to customise. See [docs/controller.md](docs/controller.md).

## Running an executor

```bash
docker build -f docker/executor.Dockerfile -t job-executor .
docker run -d \
  -e Executor__ControllerUrl=https://controller.example.com/executor-api \
  -e Executor__RegistrationToken=<token> \
  -e Executor__MaxParallelTasks=4 \
  -e Executor__LiteLlm__Url=http://litellm:4000 \
  -e Executor__LiteLlm__ApiKey=<key> \
  job-executor
```

Prefer Docker secrets over `-e` for tokens and keys: files in `/run/secrets` named `Executor__RegistrationToken`, `Executor__LiteLlm__ApiKey` are loaded automatically (see [docs/executor.md](docs/executor.md#docker-secrets)). All settings and the tags/capacity model are described in [docs/executor.md](docs/executor.md); the wire protocol is in [docs/protocol.md](docs/protocol.md).

## Repository layout

| Path | Contents |
| --- | --- |
| `src/JobController.Contracts` | DTOs shared by both sides: `Jobs/` (submissions, results, state), `Executors/`, `Protocol/` (register/poll/update messages) |
| `src/JobController` | The control plane library (NuGet package). Entry points `AddJobController` and the endpoint mappers sit in the root namespace; `Abstractions/` (`IJobController`, `IJobStore`, `ILoadBalancer`), `Services/`, `Storage/`, `Balancing/` |
| `src/JobExecutor` | The executor ASP.NET app that goes in the container: `Configuration/`, `Client/` (controller protocol), `Hosting/` (polling loop), `Execution/` (runner, job context, variables, processes), `Handlers/` (`Tasks/`, `Ai/`), `Helpers/` (Python/Node context helpers) |
| `samples/JobController.Sample` | Minimal controller host |
| `docker/` | Dockerfiles for the executor and the sample controller |
| `tests/JobController.Tests` | `Controller/` and `Executor/` unit tests, `EndToEnd/` tests (real controller + executor + git repo) |

Namespaces follow the folders (`JobController.Services`, `JobExecutor.Handlers.Ai`, ...).

## Security notes

- Jobs run arbitrary code. Isolation is per job *process and workspace*, not per container: anything with job-submission rights can run code as the executor user and read the executor's environment (e.g. provider API keys). Protect the management API, and run untrusted work in separate executors.
- Executors authenticate with a registration token and then a per-executor bearer token. Serve the controller over HTTPS.
- `Secrets` in a job and repository tokens are redacted from logs and results, and the executor's own `Executor__*` settings are removed from job environments. Redaction is by exact value, so it is a safety net, not a guarantee.
- The default store keeps job secrets in memory; a custom `IJobStore` that persists jobs persists their secrets too.

## License

MIT — see [LICENSE](LICENSE).
