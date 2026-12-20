# Task repository layout

The tasks repository is a normal git repository, separate from your application. The application tells the library where it lives (see [host-api.md](host-api.md)).

```
tasks-repo/
├── tasks/                      # configurable: JobControllerOptions.TasksPath
│   ├── nightly-cleanup/        # folder name = default task id
│   │   ├── task.yaml           # required: definition
│   │   └── main.csx            # required: the script named by script.file
│   ├── sync-prices/
│   │   ├── task.yaml
│   │   ├── main.py
│   │   └── helpers.py          # extra files are allowed and ship with the task
│   └── _shared/                # folders starting with '_' are ignored (not tasks)
└── README.md
```

## Rules

1. One task = one direct sub-folder of `TasksPath`. Nesting deeper is not scanned.
2. Each task folder must contain `task.yaml` (exact name, lowercase).
3. The script named by `script.file` must exist inside the task folder; paths that escape the folder are rejected.
4. The task id is `id` from the YAML or, when omitted, the folder name. Ids must be unique across the repository and match `^[a-z0-9][a-z0-9_-]{0,62}$`.
5. Folders whose name starts with `_` or `.` are ignored, which is handy for shared code or documentation.
6. The tasks run from the checkout of the configured branch. To change a task, commit to that branch; the library picks it up on the next sync.

## Change handling

Each sync compares task content (YAML plus script bytes). Only changed tasks are rescheduled. A task with an invalid definition is reported as `Invalid` through the API with its validation errors, and its last good version (if any) continues to run.

See [examples/](examples/) for a working layout.
