# JobController bootstrap for Python tasks. Protocol: JSON payload on stdin; log lines "LEVEL: message" on stderr;
# the final stdout line is {"output": <value>}. print() output is routed to the log, never to the result channel.
import asyncio
import importlib.util
import inspect
import json
import os
import sys


def run():
    real_stdout = sys.stdout
    payload = json.loads(sys.stdin.read())
    sys.stdout = sys.stderr  # user print() -> log

    class Log:
        @staticmethod
        def _write(level, message):
            sys.stderr.write("%s: %s\n" % (level, message))
            sys.stderr.flush()

        def debug(self, message): self._write("DEBUG", message)
        def info(self, message): self._write("INFO", message)
        def warn(self, message): self._write("WARN", message)
        def error(self, message): self._write("ERROR", message)

    class Context:
        pass

    ctx = Context()
    ctx.taskId = payload["taskId"]
    ctx.runId = payload["runId"]
    ctx.attempt = payload["attempt"]
    ctx.trigger = payload["trigger"]
    ctx.parameters = payload["parameters"] or {}
    ctx.secrets = payload.get("secrets") or {}
    ctx.log = Log()

    script = payload["script"]
    sys.path.insert(0, os.path.dirname(script))
    spec = importlib.util.spec_from_file_location("task_script", script)
    module = importlib.util.module_from_spec(spec)
    sys.modules["task_script"] = module
    spec.loader.exec_module(module)

    main = getattr(module, "main", None)
    if not callable(main):
        raise RuntimeError("The script must define a function main(ctx).")

    result = main(ctx)
    if inspect.isawaitable(result):
        async def await_it():
            return await result
        result = asyncio.run(await_it())

    real_stdout.write("\n" + json.dumps({"output": result}, default=str, separators=(",", ":"), ensure_ascii=False) + "\n")
    real_stdout.flush()


run()
