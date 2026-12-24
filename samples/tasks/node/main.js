const ctx = require('jobcontext'); // provided by the executor
console.log(`${ctx.task_name} (${ctx.task_runtime}) on ${ctx.executor_name}`);
console.log(`started ${ctx.started_at}; triggered by '${ctx.trigger}'; meta=${JSON.stringify(ctx.meta)}`);
console.log(`source ${ctx.repo_url} @ ${ctx.commit_short}`);
