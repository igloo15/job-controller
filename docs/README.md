# JobController documentation

| Document | Contents |
|---|---|
| [architecture.md](architecture.md) | Components, data flow, extension points |
| [task-repository.md](task-repository.md) | Layout of the git repository that holds tasks |
| [task-schema.md](task-schema.md) | Every field of `task.yaml` |
| [validating-tasks.md](validating-tasks.md) | Check a tasks repository in CI with the `jobcontroller` tool |
| [scripting.md](scripting.md) | What a script receives and returns, per language |
| [host-api.md](host-api.md) | Configuring the library and using `IJobController` in your app |
| [schemas/task.schema.json](schemas/task.schema.json) | Machine readable JSON Schema for `task.yaml` |
| [examples/](examples/) | A sample tasks repository |

Tip: add this to the top of a `task.yaml` for editor validation and autocomplete (VS Code with the YAML extension):

```yaml
# yaml-language-server: $schema=https://raw.githubusercontent.com/igloo15/job-controller/main/docs/schemas/task.schema.json
```
