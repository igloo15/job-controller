"""Job context helper: `from jobcontext import ctx`  ->  ctx.job_name, ctx["started_date"], ctx.meta["region"] ..."""
import json
import os


class Context(dict):
    def __getattr__(self, name):
        try:
            return self[name]
        except KeyError:
            raise AttributeError(name) from None


def _load():
    path = os.environ.get("JOB_CONTEXT_FILE")
    if not path:
        return {}
    with open(path, encoding="utf-8") as f:
        return json.load(f)


ctx = Context(_load())
