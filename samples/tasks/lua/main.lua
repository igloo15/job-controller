local ctx = dofile(os.getenv("JOB_CONTEXT_LUA"))
print(ctx.task_name .. " (" .. ctx.task_runtime .. ") on " .. ctx.executor_name)
print("started " .. ctx.started_at .. "; triggered by '" .. ctx.trigger .. "'")
for k, v in pairs(ctx.meta) do print("meta." .. k .. " = " .. v) end
