# Task format

A `Task` job points at a repository and a folder inside it. The folder must contain a `task.yaml`:

| Field | Required | Meaning |
| --- | --- | --- |
| `runtime` | yes | `python` (`python3 entry`), `node` (`node entry`, TypeScript works on Node ≥ 22.18), `dotnet` (`dotnet run entry -- args`, file-based C# apps), `bash` (`bash entry`), `lua` (`lua entry`, Lua 5.4), or `command` (`bash -c entry`) |
| `entry` | yes | Script path relative to the task folder (for `command`, a shell command line) |
| `args` | no | Arguments appended to the command |
| `env` | no | Environment variables (overridden by the job's `env`, then `secrets`) |
| `setup` | no | Shell commands run in the task folder before the entry. A failing command fails the job |
| `timeoutSeconds` | no | Used only if the job itself specifies no `timeoutSeconds` |
| `name` | no | Display name used in logs |

The script runs with the task folder as its working directory. Available environment variables: the job context (`JOB_ID`, `JOB_NAME`, `JOB_STARTED_AT`, `JOB_TRIGGER`, `JOB_META_*`, … — see [context.md](context.md)), plus the job's `env` and `secrets`, plus the container's own environment (except `Executor__*`).

Exit code 0 succeeds the job; anything else fails it. Standard output is returned as `result.output`; standard output and error stream to the job log.

The repository is fetched shallowly (`git fetch --depth 1`) at `ref` (a branch, tag or commit SHA; default: the remote's default branch). Private repositories: set `repository.token` (and `username` if the host needs one, e.g. `x-access-token`); it is sent as an HTTP basic-auth header and redacted from logs.

## AI jobs

An `Ai` job clones the repository once, then runs each prompt as `opencode run --format json [--model m] [--agent a] "<prompt>"`. If the executor is configured with a LiteLLM service ([executor.md](executor.md#litellm)), `ai.model` names a LiteLLM model and all calls go through it. Otherwise provider credentials reach OpenCode as environment variables — either set on the executor container (`ANTHROPIC_API_KEY`, ...) or per job via `secrets`. OpenCode configuration can be supplied with `OPENCODE_CONFIG_CONTENT` in `env`. The result holds the response (`output`, `json`) and the `git diff` of changes made in the clone (`diff`); nothing is pushed, and the clone is discarded.

Make sure the OpenCode permission settings you use allow it to work non-interactively; a prompt that waits for approval will run until the job times out.

### AI response format

OpenCode is run with `--format json`, which makes it emit JSON *events*; the executor takes the model's final text message from them. **Your prompt must define the JSON schema** you want back, for example: "Reply with only a JSON object `{ "risks": [{ "file": string, "reason": string }] }`". `result.output` holds the raw text, `result.json` the parsed value. If the answer is not valid JSON the job fails (the raw text is still in `result.output`).

### Several prompts, retries

```json
{ "kind": "Ai",
  "repository": { "url": "https://github.com/acme/app.git" },
  "ai": {
    "model": "gpt-4o",
    "prompts": [
      { "name": "risks",    "prompt": "List risky modules. Reply only with JSON {\"risks\":[{\"file\":string,\"why\":string}]}" },
      { "name": "language", "prompt": "Main language? Reply only with JSON {\"language\":string}", "model": "gpt-4o-mini" }
    ],
    "maxAttempts": 3, "promptTimeoutSeconds": 300, "maxParallelPrompts": 2
  } }
```

- `ai.prompt` (one prompt) and `ai.prompts` (many) can be combined; `prompt` runs first. Per-prompt `model`/`agent` override the job's.
- Every prompt runs in **its own git worktree** of the one clone, so prompts never see each other's edits and each `diff` is independent. `maxParallelPrompts` (default 1) lets several run at once.
- The job finishes when all prompts have finished. `result.responses[]` has one entry per prompt (`name`, `prompt`, `succeeded`, `attempts`, `output`, `json`, `diff`, `error`). A job with exactly one prompt also fills `result.output/json/diff`. The job is `Succeeded` only if every prompt succeeded; otherwise `Failed` ("2 of 3 prompts failed.") with the successful responses still reported.
- **Retries:** a try is retried (up to `maxAttempts`, default 3 from `Executor:Ai:MaxAttempts`) when OpenCode exits non-zero, returns nothing, exceeds `promptTimeoutSeconds`, or its final message is not a JSON object/array (code fences and surrounding prose are tolerated). Each retry starts from a pristine checkout after a growing delay (`Executor:Ai:RetryDelaySeconds` × n); after invalid JSON the retry also asks the model to reply with only valid JSON. A missing `opencode` binary or model is not retried.

## Timeouts

When a job exceeds its timeout the executor kills the whole process tree and reports `TimedOut`. The limit is the first that applies:

1. the job's `timeoutSeconds`
2. the task's `timeoutSeconds` in `task.yaml` (tasks only)
3. the executor's per-runtime limit, `Executor:RuntimeTimeoutSeconds:<runtime>` (`python`, `node`, `dotnet`, `bash`, `lua`, `command`, and `ai` for a whole AI job)
4. the executor's `Executor:DefaultTimeoutSeconds` (3600)

`Executor:MaxTimeoutSeconds` (default 0 = off) is a ceiling on all of the above, so jobs cannot ask for more than the operator allows. For tasks the clock starts after the repository is cloned (the clone itself is bounded by the initial limit). For AI jobs the timeout covers all prompts together; `promptTimeoutSeconds` bounds each try of each prompt (and a prompt try that times out is retried, unlike the job timeout).
