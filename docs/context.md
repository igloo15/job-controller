# Job context and prompt variables

Every job knows a set of facts about itself. The executor delivers them in the way that suits the consumer:

| Consumer | How |
| --- | --- |
| **Any task** | environment variables `JOB_<NAME>` (e.g. `JOB_STARTED_AT`, `JOB_META_REGION`) |
| **Any task** | `$JOB_CONTEXT_FILE` — a JSON file (`context.json`), custom metadata grouped under `meta` |
| **Python** | `from jobcontext import ctx` → `ctx.started_at`, `ctx["trigger"]`, `ctx.meta["region"]` |
| **Node** | `const ctx = require('jobcontext')` (CommonJS; from ESM read `JOB_CONTEXT_FILE` yourself) |
| **Lua** | `local ctx = dofile(os.getenv("JOB_CONTEXT_LUA"))` → `ctx.started_at`, `ctx.meta.region` |
| **.NET** (file-based apps) | parse `JOB_CONTEXT_FILE` with `System.Text.Json`, or read the env vars |
| **AI prompts** | `{{name}}` placeholders in the prompt text |
| **Task `args` / `env` values** in `task.yaml` | `{{name}}` placeholders (not in `setup` or a `command` entry: those go through a shell, and some values come from untrusted sources) |

The files live in the job workspace *next to* the clone, so they never appear in an AI job's `diff`.

## Variables

| Variable | Example | Notes |
| --- | --- | --- |
| `job_id` | `3f6c…` | |
| `job_name` | `nightly-review` | |
| `job_kind` | `task` / `ai` | |
| `job_attempt`, `job_max_attempts` | `1`, `3` | controller-level attempts (re-queues after a lost executor) |
| `job_priority`, `job_tags` | `0`, `python,ai` | tags comma-separated |
| `job_timeout_seconds` | `600` | the effective timeout (tasks: after `task.yaml` is read) |
| `started_at` | `2026-03-04T05:06:37Z` | when the executor started the job, UTC |
| `started_date`, `started_time`, `started_unix` | `2026-03-04`, `05:06:37`, `1772600797` | |
| `created_at`, `queued_seconds` | | when it was submitted; how long it waited |
| `executor_name`, `executor_id`, `executor_tags` | `exec-7` | |
| `trigger` | `webhook` | **why** it ran: `JobSubmission.Trigger` (`unspecified` if not set) |
| `submitted_by` | `ci-bot` | `JobSubmission.SubmittedBy` |
| `meta.<key>` | `meta.ticket` → `ABC-1` | your own `JobSubmission.Metadata`; env `JOB_META_TICKET` |
| `repo_url` | | credentials removed |
| `repo_ref` | `main` / `default` | the ref that was requested |
| `commit_sha`, `commit_short`, `commit_subject`, `commit_author`, `commit_date` | | what was actually checked out |
| `workspace`, `repo_dir` | `/work/…` | |
| `task_name`, `task_path`, `task_runtime` | `Sync prices`, `tasks/sync`, `python` | tasks only |
| `prompt_name`, `prompt_index`, `prompt_count`, `prompt_attempt`, `model` | `risks`, `2`, `3`, `1`, `litellm/gpt-4o` | AI prompts only; re-evaluated on every retry |
| `now`, `today` | | the time the prompt is rendered (not available as env/file) |

## Prompt substitution rules

```
Review the changes in {{repo_url}} at {{commit_short}} ("{{commit_subject}}") for {{meta.team|the team}}.
Today is {{started_date}}; this run was triggered by {{trigger}}. Reply with only JSON: …
```

- `{{name}}` or `{{ name }}`; case-insensitive. `{{name|fallback}}` is used when the variable doesn't exist.
- `\{{name}}` produces the literal text `{{name}}`.
- Unknown names without a fallback are left as written and a warning is added to the job log.
- Substituted values are not scanned again, so a commit subject containing `{{…}}` stays literal.
- `PromptResult.renderedPrompt` shows what was actually sent; `prompt` keeps your template.
- Values such as `commit_subject` or `meta.*` can be attacker-influenced; treat them like any user input to an LLM.
