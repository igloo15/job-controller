# Contributing

Thanks for helping out.

## Setup

1. Install the .NET SDK (the library targets `net10.0`).
2. `git clone` the repository, then `dotnet build && dotnet test`.

## Layout

| Path | Purpose |
|---|---|
| `src/JobController` | The library |
| `src/JobController.ScriptHost` | Worker process for out-of-process C# tasks (built and copied into the library's output) |
| `src/JobController.Cli` | `jobcontroller` dotnet tool: `validate` and `list` for task repositories |
| `tests/JobController.Tests` | xUnit v3 tests (NSubstitute for mocks) |
| `docs/` | User docs and the `task.yaml` JSON Schema |

## Workflow

1. Open an issue first for anything non-trivial.
2. Branch from `main` (`feature/<topic>` or `fix/<topic>`).
3. Keep changes focused; add or update tests and docs with the code.
4. Add a line under **Unreleased** in [CHANGELOG.md](CHANGELOG.md).
5. Open a pull request. CI must pass (`dotnet build -c Release` treats warnings as errors).

Commit messages: short imperative subject (`Add Lua executor`), details in the body if needed.

## Code guidelines

- Nullable reference types are on; do not suppress warnings without a comment.
- Public API needs XML docs. Keep the public surface small: default to `internal`.
- Program against the abstractions in `Abstractions/` so implementations stay replaceable.
- Async all the way, and pass `CancellationToken` through. Never block on async code.
- Avoid allocations on hot paths (schedule evaluation, run dispatch).
- Adding a **third-party dependency** needs discussion in the issue first: state what it does, why not to write it ourselves, its license and maintenance status. Versions are centralised in `Directory.Packages.props`.

## Tests

- Unit-test pure logic (schema validation, schedule calculation, reconcile diff) without touching the network.
- Use a local bare git repository created in a temp folder for git tests.
- Executor tests run real scripts from small fixtures. Python tests are skipped when no interpreter is found.

## Changing the task schema

The schema is a public contract. Update together: `docs/schemas/task.schema.json`, `docs/task-schema.md`, the loader and its tests. Breaking changes require bumping `schemaVersion`.

## Reporting security issues

Do not file a public issue; contact the maintainer privately.
