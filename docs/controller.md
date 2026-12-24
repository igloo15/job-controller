# Controller library

```csharp
builder.Services.AddJobController(o =>
{
    o.RegistrationToken = "…";                 // required unless AllowUnauthenticatedRegistration
    o.OfflineAfter = TimeSpan.FromSeconds(30); // silent executors are marked offline
});
app.MapJobControllerExecutorEndpoints("/executor-api");
app.MapJobControllerApi("/api");               // optional; no auth built in – chain RequireAuthorization()
```

## Jobs

`JobSubmission` also carries `trigger`, `submittedBy` and `metadata` that the job sees as context ([context.md](context.md)). `JobSubmission` fields (AI jobs: `ai.prompt` and/or `ai.prompts[]`, `ai.maxAttempts`, `ai.promptTimeoutSeconds`, `ai.maxParallelPrompts`; the result lists a response per prompt): `kind`, `repository`, `task`/`ai`, `tags`, `priority` (higher first), `timeoutSeconds`, `maxAttempts` (default 1), `env`, `secrets`, `name`.

States: `Queued → Assigned → Running → Succeeded | Failed | Cancelled | TimedOut`.

- **Cancel**: queued jobs cancel immediately; assigned/running jobs are cancelled by the executor on its next poll (a long poll is woken at once).
- **Lost jobs**: if an executor goes offline (no poll for `OfflineAfter`) or stops reporting a job it was given (`LostJobGrace`), the job is re-queued if attempts remain, otherwise `Failed`.
- Finished jobs are pruned after `JobRetention` (24 h); offline executors after `ExecutorRetention` (1 h).

## Load balancing

Executors pull work, so the balancer decides how many queued jobs a *polling* executor may take. The default `LeastLoadedLoadBalancer`: an executor yields to competing executors (online, free capacity, tag-compatible) that are less utilised, and splits what remains evenly with equally loaded ones; busier executors don't hold it back. Jobs are always picked by priority, then age, and only if the executor has every required tag. Implement `ILoadBalancer` to change the policy.

## Extension points

- `IJobStore` — persistence (`AddAsync/GetAsync/ListAsync/UpdateAsync/RemoveFinishedBeforeAsync`). The controller serialises access. Records are mutated and then passed to `UpdateAsync`, so a database-backed store must save on `UpdateAsync`. Executor registrations are kept in memory; after a controller restart executors simply re-register.
- `ILoadBalancer`.

## Limits

A single controller instance is assumed (one in-process lock). Running several controller replicas against a shared store would need a distributed claim in `IJobStore` and a shared executor registry.
