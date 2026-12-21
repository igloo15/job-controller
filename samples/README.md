# JobController sample host

A small ASP.NET application that references the library the way a real host would, plus a dashboard and a Docker setup so you can see the whole system run.

What it shows:

- `AddQuartz()` with a **host-owned job** (`HostHeartbeatJob`) running next to the task jobs on the same scheduler
- `AddJobController(configuration)` bound from `appsettings.json` / environment variables
- the `IJobController` API exposed as minimal-API endpoints (`/api/...`) and a live dashboard at `/`
- a health endpoint (`/health`) driven by `GetSyncStatus()`

> The sample endpoints are **unauthenticated** on purpose. The library maps no HTTP routes itself; add authentication and authorization before exposing anything like them.

## Option 1: Docker Compose (everything included)

```bash
docker compose up --build
```

| URL | What |
|---|---|
| <http://localhost:8080> | Dashboard |
| <http://localhost:8080/api/status> | Task states as JSON |
| <http://localhost:8080/health> | Healthy once a sync has succeeded |
| `git://localhost:9418/tasks.git` | The tasks repository (anyone can push) |

Two containers start:

- **`tasks-repo`**: a git server seeded with [docs/examples](../docs/examples). It accepts pushes without authentication, for local testing only.
- **`app`**: this sample, on an image that also carries **Python 3** and **Node 24**, which the Python and TypeScript tasks need. C#, JavaScript and Lua run inside the .NET process and need nothing extra.

### Change tasks live

```bash
git clone git://localhost:9418/tasks.git && cd tasks
mkdir tasks/hello
cat > tasks/hello/task.yaml <<'YAML'
schemaVersion: 1
name: Hello
schedule:
  interval: PT5S
script:
  language: lua
  file: main.lua
YAML
echo 'function main(ctx) ctx.log.info("hi") return { greeting = "hi" } end' > tasks/hello/main.lua
git add -A && git commit -m "Add hello" && git push origin main
```

Within about 10 seconds (the sync interval) the task appears on the dashboard and starts running. Break a task's `task.yaml` and push to see the validation error appear while the last good version keeps running. Use **Sync now** on the dashboard to skip the wait.

### Useful commands

```bash
docker compose logs -f app      # script logs appear under JobController.Scripts.<taskId>
docker compose down -v          # stop and remove containers and volumes
APP_PORT=9090 GIT_PORT=9419 docker compose up   # if 8080 or 9418 are taken
```

### Using a private HTTPS repository

Point the app at it, with a token, instead of the bundled git server (see the commented lines in [docker-compose.yml](../docker-compose.yml)):

```bash
JobController__Repository__Url=https://github.com/acme/tasks.git \
JobController__Repository__Credentials__Username=x-access-token \
JobController__Repository__Credentials__Password=$TOKEN \
docker compose up app --no-deps
```

HTTPS credentials are implemented but are **not exercised by the bundled compose setup**, because its git server has no authentication.

## Option 2: run locally

```bash
dotnet run --project samples/JobController.Sample
```

Opens on <http://localhost:5080>. With no repository configured, the sample builds a throw-away local git repository from the example tasks, so it works with zero setup. Python and TypeScript tasks need `python3` and `node` (22.18+) on your PATH; without them those runs fail with an error that names the setting to change, and the other languages are unaffected.

To use your own repository set `JobController:Repository:Url` (and `Branch`, `Credentials`) in `appsettings.json`, user-secrets or environment variables.

## New in the sample

- Dashboard: **Pause / Resume** per task and a **Logs** button per run (`/api/runs/{id}/logs`).
- `secret-demo` task: reads `DEMO_TOKEN` (set in `docker-compose.yml`) and shows it masked as `***` in the run log.
- Push webhook at `POST /hooks/git`, mapped when `JobController__Webhook__Secret` is set (compose sets a dev value; GitLab-style `X-Gitlab-Token` works with `curl`).
- `ConsoleRunListener` is an example `IRunListener`; run history, logs and pause state persist in SQLite under `/data/state`.
