from jobcontext import ctx  # provided by the executor

print(f"{ctx.task_name} ({ctx.task_runtime}) on {ctx.executor_name}")
print(f"started {ctx.started_at}, waited {ctx.queued_seconds}s in the queue, attempt {ctx.job_attempt}")
print(f"triggered by '{ctx.trigger}' from {ctx.submitted_by}; meta={dict(ctx.meta)}")
print(f"source {ctx.repo_url} @ {ctx.commit_short}: {ctx.commit_subject}")
