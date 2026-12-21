# Validating a tasks repository in CI

The `jobcontroller` tool checks a tasks repository exactly as the running app would (YAML, JSON Schema, cron, time zones, durations, script files, ids), so a bad commit fails its pull request instead of failing in production.

```bash
dotnet tool install -g JobController.Cli
jobcontroller validate .                       # text output
jobcontroller validate . --format json         # machine readable
jobcontroller validate . --format github       # ::error annotations in GitHub Actions
jobcontroller list .                           # table of tasks, schedules and languages
```

Options: `--tasks-path <folder>` (default `tasks`), `--format text|json|github`.
Exit codes: `0` valid, `1` invalid tasks found, `2` usage or I/O error.

## GitHub Actions example (in the tasks repository)

```yaml
name: validate-tasks
on: [pull_request]
jobs:
  validate:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with: { dotnet-version: 10.0.x }
      - run: dotnet tool install -g JobController.Cli
      - run: jobcontroller validate . --format github
```

From code, use `TaskRepositoryValidator.ValidateAsync(path, tasksPath)`, which returns the loaded tasks and the errors by folder.
