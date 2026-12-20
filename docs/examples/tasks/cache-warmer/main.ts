interface Context {
  taskId: string;
  parameters: { regions: string[] };
  log: { info(message: string): void };
}

export async function main(ctx: Context): Promise<{ warmed: string[] }> {
  const warmed: string[] = [];
  for (const region of ctx.parameters.regions) {
    ctx.log.info(`warming ${region}`);
    warmed.push(region);
  }
  return { warmed };
}
