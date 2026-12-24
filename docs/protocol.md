# Executor ↔ controller protocol

JSON over HTTP, initiated by the executor. Property names are camelCase and enums are strings. The paths below are relative to the executor's `ControllerUrl` (default mapping `/executor-api`). DTOs: `src/JobController.Contracts/` (`Protocol/` for the executor wire messages, `Jobs/` and `Executors/` for the management API).

## `POST register`
```json
{ "registrationToken": "…", "name": "exec-1", "capacity": 2, "tags": ["python","ai"], "version": "1.0.0" }
```
→ `200 { "executorId": "guid", "token": "…" }`, or `401` for a wrong token. Use `Authorization: Bearer <token>` afterwards.

## `POST poll`
The heartbeat *and* the work request.
```json
{ "accepting": true, "capacity": 2, "tags": ["python"], "waitSeconds": 20,
  "running": [ { "jobId": "guid", "state": "Running" } ] }
```
→ `200`
```json
{ "jobs": [ { "jobId": "guid", "attempt": 1, "job": { "kind": "Ai", "repository": {…}, "ai": {…}, "env": {…}, "secrets": {…}, … } } ],
  "cancelJobIds": ["guid"] }
```
Empty `jobs` and `cancelJobIds` means "OK, nothing for you". With `waitSeconds > 0` the controller holds the request until there is work for this executor, a cancel for it, or the wait (capped by `MaxLongPoll`) expires. `401` means the token is unknown: register again. `accepting: false` (draining, or no free slots) never receives jobs.

## `POST jobs/{id}/update`
```json
{ "state": "Running|Succeeded|Failed|Cancelled|TimedOut", "logs": ["line", "…"], "result": { "exitCode": 0, "output": "…", "diff": "…" }, "error": "…" }
```
Sent when the job starts (`Running`), as log batches (`Running` + `logs`), and once with the terminal state. `204` ok; `404`/`409` mean the controller no longer wants updates for that job from this executor (drop it); `401` register again.

## Management API (host-side, optional)

`POST /api/jobs`, `GET /api/jobs?state=&tag=&executorId=`, `GET /api/jobs/{id}`, `GET /api/jobs/{id}/logs?offset=`, `POST /api/jobs/{id}/cancel`, `GET /api/executors`, `GET /api/executors/{id}`.
