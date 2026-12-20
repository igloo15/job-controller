function main(ctx)
  ctx.log.info("alive: " .. ctx.taskId)
  return { ok = true }
end
