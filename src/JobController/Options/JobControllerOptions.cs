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

    /// <summary>Name of the Quartz scheduler to use. Null uses the host's default scheduler.</summary>
    public string? SchedulerName { get; set; }

    /// <summary>Upper bound on tasks executing at the same time across the host.</summary>
    public int MaxConcurrentRuns { get; set; } = Environment.ProcessorCount;

    /// <summary>Completed runs retained in memory per task.</summary>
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
