# Job executor

An ASP.NET app (`src/JobExecutor`) packaged by `docker/executor.Dockerfile`. The image is based on the .NET SDK image and adds git, Python 3 (+pip, venv), Node 24, Lua 5.4, bash and the `opencode` CLI.

## Configuration

Bound from the `Executor` section. Defaults live in `appsettings.json` next to the executor. Sources, lowest to highest precedence:

1. `appsettings.json`, then `appsettings.{Environment}.json`
2. environment variables, with `__` for `:` (`Executor__ControllerUrl`, `Executor__Tags__0`, `Logging__LogLevel__Default`)
3. command-line arguments (`--Executor:MaxParallelTasks=4`)
4. secret files in `/run/secrets` (see [Docker secrets](#docker-secrets))

The settings are validated at startup: a missing or malformed `ControllerUrl`, or a non-positive capacity, stops the executor with a message naming the setting instead of retrying forever. Log levels are set under `Logging:LogLevel` (for example `Logging__LogLevel__JobExecutor=Debug` for per-process and per-request detail).

| Setting | Default | Meaning |
| --- | --- | --- |
| `ControllerUrl` | – (required) | Controller's executor endpoint base, e.g. `http://controller:8080/executor-api` |
| `RegistrationToken` | – | Must match the controller's `RegistrationToken` |
| `Name` | machine name | Shown in executor status |
| `Tags` | image sets `python,node,dotnet,bash,lua,ai` | Capabilities. A job with `tags` only runs on executors having all of them. Set as `Executor__Tags__0`, `Executor__Tags__1`, … |
| `MaxParallelTasks` | 2 | Concurrent jobs (the executor's capacity) |
| `PollIntervalSeconds` | 5 | Minimum gap between polls |
| `LongPollSeconds` | 20 | How long the controller may hold a poll open waiting for work (0 = plain polling) |
| `WorkRoot` | `/work` in image | Per-job workspaces live here and are deleted afterwards |
| `KeepWorkspaces` | false | Keep workspaces for debugging |
| `LiteLlm:Url` | – | LiteLLM service address (e.g. `http://litellm:4000`). When set, AI jobs are routed through it (see below) |
| `LiteLlm:ApiKey` | – | LiteLLM API key; given only to the OpenCode process, redacted from logs |
| `LiteLlm:DefaultModel` | – | LiteLLM model name for AI jobs that specify none |
| `OpenCodePath` / `GitPath` | `opencode` / `git` | Tool locations |
| `DefaultTimeoutSeconds` | 3600 | Timeout when nothing more specific applies |
| `RuntimeTimeoutSeconds:<runtime>` | – | Per-runtime timeout (`python`, `node`, `dotnet`, `bash`, `lua`, `command`, `ai`), e.g. `Executor__RuntimeTimeoutSeconds__python=300` |
| `MaxTimeoutSeconds` | 0 (off) | Ceiling no job may exceed, whatever it requests |
| `Ai:MaxAttempts` | 3 | Tries per AI prompt (job can override) |
| `Ai:RetryDelaySeconds` | 2 | Retry *n* waits *n* × this |
| `Ai:PromptTimeoutSeconds` | 600 | Limit for one try of one prompt |
| `Ai:MaxParallelPrompts` | 1 | Prompts of one job run at once |
| `MaxOutputChars` | 1000000 | Cap on captured output per process |
| `ShutdownGraceSeconds` | 30 | On SIGTERM: stop taking jobs, wait this long for running ones |

## Behaviour

- On start it registers, then loops: poll → start returned jobs → cancel requested jobs → pause (shortened when a job finishes).
- Each job runs in its own workspace and child process tree; cancel and timeout kill the whole tree.
- Logs are batched to the controller about once a second; the final result is retried with backoff if the controller is unreachable.
- If the controller forgets the executor (restart) the next poll gets `401` and the executor re-registers.
- On shutdown past the grace period, remaining jobs are aborted *without* reporting, so the controller notices the executor vanished and re-queues them if `maxAttempts` allows.
- `GET :8080/healthz` and `GET :8080/status` (registration, running job ids, last poll time).

Scale by running more containers (`docker compose up --scale executor=5`).

## LiteLLM

With `Executor__LiteLlm__Url` set, each AI job gets a generated OpenCode config (`OPENCODE_CONFIG_CONTENT`) that declares LiteLLM as an OpenAI-compatible provider (`<url>/v1`), with the API key referenced as `{env:LITELLM_API_KEY}` rather than embedded. The model is `Ai.Model` (a LiteLLM model name; a leading `litellm/` is accepted) or `LiteLlm:DefaultModel`, and OpenCode is invoked with `--model litellm/<name>`. A job that supplies its own `OPENCODE_CONFIG_CONTENT` env var keeps it (the key and model are still passed). Task jobs never see the LiteLLM key.

## Docker secrets

The executor loads every file in `/run/secrets` (override with `SecretsPath`) as configuration, after environment variables so secrets win. A file named like the setting with `__` in place of `:` sets it, and trailing newlines are trimmed:

| Secret name | Setting |
| --- | --- |
| `Executor__RegistrationToken` | `Executor:RegistrationToken` |
| `Executor__LiteLlm__ApiKey` | `Executor:LiteLlm:ApiKey` |

`docker-compose.yml` shows the wiring (`target:` sets the in-container file name). The sample controller reads `JobController__RegistrationToken` the same way. Docker Swarm secrets work identically.
