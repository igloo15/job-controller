namespace JobController.Options;

/// <summary>Top level configuration, bound from the <c>JobController</c> configuration section or set in code.</summary>
public sealed class JobControllerOptions
{
    public const string SectionName = "JobController";

    /// <summary>The git repository that holds the tasks.</summary>
    public GitRepositoryOptions Repository { get; set; } = new();

    /// <summary>Repository-relative folder containing one sub-folder per task. Use "" for the repo root.</summary>
    public string TasksPath { get; set; } = "tasks";

    /// <summary>How often to fetch the repository and reload changed tasks. <see cref="TimeSpan.Zero"/> disables polling.</summary>
    public TimeSpan SyncInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>Where the repository is cloned. Defaults to a folder under the system temp path.</summary>
    public string? LocalPath { get; set; }

    /// <summary>
    /// Where JobController keeps its own state: the run-history database and the immutable snapshots tasks execute from.
    /// Put it on a persistent volume to keep history and the last-good task versions across restarts.
    /// Defaults to a folder under the system temp path.
    /// </summary>
    public string? StatePath { get; set; }

    /// <summary>Where run history, run logs and pause state are stored.</summary>
    public HistoryOptions History { get; set; } = new();

    /// <summary>Settings for C# tasks.</summary>
    public CSharpExecutorOptions CSharp { get; set; } = new();

    /// <summary>Settings for the optional git webhook endpoint (<c>MapJobControllerWebhook</c>).</summary>
    public WebhookOptions Webhook { get; set; } = new();

    /// <summary>Name of the Quartz scheduler to use. Null uses the host's default scheduler.</summary>
    public string? SchedulerName { get; set; }

    /// <summary>Upper bound on tasks executing at the same time across the host.</summary>
    public int MaxConcurrentRuns { get; set; } = Environment.ProcessorCount;

    /// <summary>Completed runs kept in memory per task (reloaded from the database at startup). Older runs stay in the database.</summary>
    public int RunHistoryPerTask { get; set; } = 50;

    /// <summary>Settings for the Python subprocess executor.</summary>
    public PythonExecutorOptions Python { get; set; } = new();

    /// <summary>Settings for the Node/Bun subprocess executor used for TypeScript.</summary>
    public NodeExecutorOptions TypeScript { get; set; } = new();
}

public sealed class GitRepositoryOptions
{
    /// <summary>HTTPS (or local file path) clone URL.</summary>
    public string Url { get; set; } = "";

    public string Branch { get; set; } = "main";

    public GitCredentials? Credentials { get; set; }
}

/// <summary>
/// Credentials for the tasks repository. Only HTTPS username/password or personal-access-token auth is supported;
/// SSH is not available in the LibGit2Sharp NuGet package.
/// </summary>
public sealed class GitCredentials
{
    /// <summary>Username. For token auth on most hosts this can be any non-empty value (GitHub: <c>x-access-token</c>).</summary>
    public string? Username { get; set; }

    /// <summary>Password or personal access token.</summary>
    public string? Password { get; set; }
}

public sealed class NodeExecutorOptions
{
    /// <summary>JavaScript runtime to launch: <c>node</c> (default) or <c>bun</c>. Resolved from PATH when not rooted.</summary>
    public string Executable { get; set; } = "node";

    /// <summary>Extra arguments placed before the script path, e.g. <c>--experimental-strip-types</c> on older Node 22 builds.</summary>
    public IList<string> Arguments { get; set; } = [];
}

public sealed class PythonExecutorOptions
{
    /// <summary>Interpreter to launch. Resolved from PATH when not rooted.</summary>
    public string Executable { get; set; } = "python3";
}

/// <summary>Where history is persisted.</summary>
public enum HistoryMode
{
    /// <summary>A SQLite database in <see cref="JobControllerOptions.StatePath"/> (default).</summary>
    Sqlite,

    /// <summary>Nothing is persisted: history, logs and pause state are lost on restart.</summary>
    Memory,
}

public sealed class HistoryOptions
{
    public HistoryMode Mode { get; set; } = HistoryMode.Sqlite;

    /// <summary>Runs older than this are deleted. <see cref="TimeSpan.Zero"/> keeps them forever.</summary>
    public TimeSpan RetainFor { get; set; } = TimeSpan.FromDays(30);

    /// <summary>At most this many runs are kept per task (newest first). 0 means unlimited.</summary>
    public int MaxRunsPerTask { get; set; } = 1000;

    /// <summary>Log lines kept per run. When a run logs more, the oldest lines are dropped and a marker says how many.</summary>
    public int MaxLogLinesPerRun { get; set; } = 1000;
}

/// <summary>How C# tasks are executed.</summary>
public enum CSharpIsolation
{
    /// <summary>Inside the host process: fastest, compiled scripts are cached, but a script can use anything the host can and cannot be killed.</summary>
    InProcess,

    /// <summary>In a separate <c>dotnet</c> process (JobController.ScriptHost): killable on timeout and isolated from the host, at the cost of a compile on every run.</summary>
    Process,
}

public sealed class CSharpExecutorOptions
{
    public CSharpIsolation Isolation { get; set; } = CSharpIsolation.InProcess;

    /// <summary>The <c>dotnet</c> host used when <see cref="Isolation"/> is <see cref="CSharpIsolation.Process"/>.</summary>
    public string Executable { get; set; } = "dotnet";
}

public sealed class WebhookOptions
{
    /// <summary>
    /// Shared secret for the webhook. GitHub signs the body with it (<c>X-Hub-Signature-256</c>); GitLab sends it verbatim in
    /// <c>X-Gitlab-Token</c>. The endpoint is not mapped without one.
    /// </summary>
    public string? Secret { get; set; }
}
