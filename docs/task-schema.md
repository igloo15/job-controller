# `task.yaml` schema

The authoritative, machine-readable definition is [schemas/task.schema.json](schemas/task.schema.json) (JSON Schema 2020-12). It is the same schema the library validates against at load time.

## Full example

```yaml
schemaVersion: 1
id: nightly-cleanup            # optional, defaults to folder name
name: Nightly cleanup
description: Removes expired sessions.
enabled: true
tags: [maintenance, database]

schedule:
  cron: "0 0 2 * * ?"          # every day at 02:00
  timeZone: Europe/London
  runOnStartup: false

script:
  language: csharp
  file: main.csx

execution:
  timeout: PT10M
  overlap: skip
  retry:
    maxAttempts: 3
    delay: PT30S
    backoffFactor: 2

parameters:
  retentionDays: 30
```

## Fields

| Field | Required | Type | Default | Notes |
|---|---|---|---|---|
| `schemaVersion` | yes | `1` | — | Allows future breaking changes. |
| `id` | no | string | folder name | `^[a-z0-9][a-z0-9_-]{0,62}$`, unique per repository. |
| `name` | yes | string | — | Display name, 1–120 chars. |
| `description` | no | string | — | |
| `enabled` | no | bool | `true` | Disabled tasks are visible in the API but never fire. |
| `tags` | no | string[] | `[]` | Lower-case labels for filtering. |
| `schedule` | yes | object | — | See below. |
| `script` | yes | object | — | See below. |
| `execution` | no | object | see below | |
| `parameters` | no | map | `{}` | Passed to the script as `ctx.parameters`. |
| `secrets` | no | string[] | `[]` | Names of secrets the script needs, delivered as `ctx.secrets`. Values come from the host app (`JobController:Secrets:<NAME>`), never from the repository. A missing secret fails the run. Names match `^[A-Za-z_][A-Za-z0-9_]{0,63}$`. |

### `schedule` (exactly one of `cron` / `interval`)

| Field | Type | Default | Notes |
|---|---|---|---|
| `cron` | string | — | **Quartz** cron: `sec min hour day-of-month month day-of-week [year]`. Exactly one of day-of-month / day-of-week must be `?`. |
| `interval` | ISO 8601 duration | — | e.g. `PT15M`. Minimum `PT1S`. First fire is one interval after load, unless `runOnStartup`. |
| `timeZone` | string | `UTC` | IANA (`Europe/London`) or Windows id. Applies to `cron`. |
| `startAt` / `endAt` | date-time | — | Window in which the schedule is active. |
| `runOnStartup` | bool | `false` | Also run once when first loaded. |

Cron quick reference (Quartz):

| Meaning | Expression |
|---|---|
| Every minute | `0 * * * * ?` |
| Every 15 minutes | `0 0/15 * * * ?` |
| Daily 02:00 | `0 0 2 * * ?` |
| Weekdays 09:30 | `0 30 9 ? * MON-FRI` |
| First of month midnight | `0 0 0 1 * ?` |

### `script`

| Field | Type | Notes |
|---|---|---|
| `language` | `csharp` \| `python` \| `lua` \| `javascript` \| `typescript` | |
| `file` | string | Relative to the task folder. Extension must match: `.csx`, `.py`, `.lua`, `.js`/`.mjs`, `.ts`. |

### `execution`

| Field | Type | Default | Notes |
|---|---|---|---|
| `timeout` | ISO 8601 duration | `PT5M` | Run is cancelled and marked `TimedOut`. |
| `overlap` | enum | `skip` | What a firing does while the previous run is still active: `skip` (drop it), `allow` (run concurrently), `queue` (wait for the active run; at most one waiter, further firings coalesce into it), `replace` (cancel the active run, then start). |
| `warnAfter` | ISO 8601 duration | none | Raise a "slow run" event and metric when an attempt exceeds this. Must be positive and shorter than `timeout`. The run is not stopped. |
| `retry.maxAttempts` | int 1–10 | `1` | Total attempts, including the first. |
| `retry.delay` | ISO 8601 duration | `PT30S` | Wait before the first retry. |
| `retry.backoffFactor` | number ≥ 1 | `1` | Multiplier applied to the delay after each failure. |

## Validation

Load-time checks, beyond the JSON Schema:

- id uniqueness across the repository
- `script.file` exists, stays inside the task folder, and its extension matches `language`
- `cron` parses as a Quartz expression and `timeZone` resolves
- `startAt` is before `endAt`

Failures never stop other tasks from loading; they surface as `TaskState.Invalid` with the error list.
