def main(ctx):
    ctx.log.info(f"fetching {ctx.parameters['source']}")
    return {"synced": 0}
