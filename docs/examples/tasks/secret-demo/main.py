def main(ctx):
    token = ctx.secrets["DEMO_TOKEN"]
    # Secret values are masked as *** in logs, output and errors.
    ctx.log.info(f"token starts with {token[:2]} and is {len(token)} characters; full value: {token}")
    return {"tokenLength": len(token)}
