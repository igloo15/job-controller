namespace JobExecutor.Configuration;

/// <summary>Executor settings, bound from the <c>Executor</c> configuration section (environment: <c>Executor__ControllerUrl</c> etc.).</summary>
public sealed class ExecutorOptions
{
    /// <summary>Base URL of the controller's executor endpoints, for example <c>http://controller:8080/executor-api</c>.</summary>
    public string ControllerUrl { get; set; } = "";

    /// <summary>The controller's registration token.</summary>
    public string RegistrationToken { get; set; } = "";

    /// <summary>Display name reported to the controller. Defaults to the machine name.</summary>
    public string Name { get; set; } = Environment.MachineName;

    /// <summary>Capabilities advertised to the controller; jobs requiring tags only run where every tag is present.</summary>
    public string[] Tags { get; set; } = [];

    /// <summary>How many jobs may run at the same time.</summary>
    public int MaxParallelTasks { get; set; } = 2;

    /// <summary>Minimum time between polls when there is nothing to do.</summary>
    public int PollIntervalSeconds { get; set; } = 5;

    /// <summary>How long the controller may hold a poll open waiting for work. 0 disables long polling.</summary>
    public int LongPollSeconds { get; set; } = 20;

    /// <summary>Directory where each job gets its own workspace.</summary>
    public string WorkRoot { get; set; } = Path.Combine(Path.GetTempPath(), "job-executor");

    /// <summary>Keep job workspaces after the job finishes (debugging).</summary>
    public bool KeepWorkspaces { get; set; }

    /// <summary>
    /// LiteLLM gateway used by OpenCode for AI jobs. When <see cref="LiteLlmOptions.Url"/> is set, the executor generates an OpenCode
    /// provider config pointing at it and every AI job's model is routed through it.
    /// </summary>
    public LiteLlmOptions LiteLlm { get; set; } = new();

    /// <summary>Command used for AI jobs.</summary>
    public string OpenCodePath { get; set; } = "opencode";

    public string GitPath { get; set; } = "git";

    /// <summary>Timeout for jobs when nothing more specific applies. See <see cref="TimeoutPolicy"/> for the precedence.</summary>
    public int DefaultTimeoutSeconds { get; set; } = 3600;

    /// <summary>Hard ceiling: no job may run longer than this, whatever it asks for. 0 = no ceiling.</summary>
    public int MaxTimeoutSeconds { get; set; }

    /// <summary>
    /// Timeouts per runtime, overriding <see cref="DefaultTimeoutSeconds"/>. Keys: <c>python</c>, <c>node</c>, <c>dotnet</c>,
    /// <c>bash</c>, <c>lua</c>, <c>command</c> and <c>ai</c> (the whole AI job). Environment: <c>Executor__RuntimeTimeoutSeconds__python=300</c>.
    /// </summary>
    public Dictionary<string, int> RuntimeTimeoutSeconds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Defaults for AI jobs (each can be overridden by the job).</summary>
    public AiOptions Ai { get; set; } = new();

    /// <summary>Maximum characters of job output returned in a result.</summary>
    public int MaxOutputChars { get; set; } = 1_000_000;

    /// <summary>On shutdown, stop taking jobs and wait this long for running jobs to finish.</summary>
    public int ShutdownGraceSeconds { get; set; } = 30;

    /// <summary>How often buffered job logs are sent to the controller.</summary>
    public int LogFlushMilliseconds { get; set; } = 1000;
}
