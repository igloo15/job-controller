// JobController bootstrap for TypeScript/JavaScript tasks run by Node or Bun. Protocol: JSON payload on stdin; log lines
// "LEVEL: message" on stderr; the final stdout line is {"output": <value>}. console.* is routed to the log.
import { pathToFileURL } from 'node:url';

const realStdoutWrite = process.stdout.write.bind(process.stdout);
const realStderrWrite = process.stderr.write.bind(process.stderr);
const logLine = (level, message) => realStderrWrite(`${level}: ${message}\n`);
const format = (args) => args.map((a) => (typeof a === 'string' ? a : JSON.stringify(a))).join(' ');

process.stdout.write = (chunk) => realStderrWrite(chunk);
console.log = (...a) => logLine('INFO', format(a));
console.info = console.log;
console.debug = (...a) => logLine('DEBUG', format(a));
console.warn = (...a) => logLine('WARN', format(a));
console.error = (...a) => logLine('ERROR', format(a));

try {
  const chunks = [];
  for await (const chunk of process.stdin) chunks.push(chunk);
  const payload = JSON.parse(Buffer.concat(chunks).toString('utf8'));

  const ctx = {
    taskId: payload.taskId,
    runId: payload.runId,
    attempt: payload.attempt,
    trigger: payload.trigger,
    parameters: payload.parameters ?? {},
    secrets: payload.secrets ?? {},
    log: {
      debug: (m) => logLine('DEBUG', m),
      info: (m) => logLine('INFO', m),
      warn: (m) => logLine('WARN', m),
      error: (m) => logLine('ERROR', m),
    },
  };

  const mod = await import(pathToFileURL(payload.script).href);
  const main = mod.main ?? mod.default?.main ?? (typeof mod.default === 'function' ? mod.default : undefined);
  if (typeof main !== 'function') {
    throw new Error('The script must export a function main(ctx).');
  }

  const result = await main(ctx);
  await new Promise((resolve) => realStdoutWrite(`\n${JSON.stringify({ output: result ?? null })}\n`, resolve));
} catch (err) {
  realStderrWrite(`${err?.stack ?? err}\n`);
  process.exitCode = 1;
}
