function main(ctx) {
  ctx.log.info(`building report for ${ctx.parameters.recipients.length} recipient(s)`);
  return { built: true };
}
