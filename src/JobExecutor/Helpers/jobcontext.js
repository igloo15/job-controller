// Job context helper (CommonJS): const ctx = require('jobcontext');  ->  ctx.job_name, ctx.meta.region ...
const fs = require('node:fs');
const file = process.env.JOB_CONTEXT_FILE;
module.exports = file ? JSON.parse(fs.readFileSync(file, 'utf8')) : {};
