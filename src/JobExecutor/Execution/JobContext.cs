using JobController.Contracts.Jobs;
using JobExecutor.Configuration;

namespace JobExecutor.Execution;

/// <summary>Everything a job handler needs: the job, a workspace, redacted logging and process helpers.</summary>
public sealed class JobContext(
    Guid jobId,
    string name,
    JobSubmission job,
    string workspace,
    ExecutorOptions options,
    JobVariables variables,
    Action<string> sink,
    Action<TimeSpan> setTimeout,
    ILogger logger)
{
    public Guid JobId { get; } = jobId;
    public string Name { get; } = name;
    public JobSubmission Job { get; } = job;
    public string Workspace { get; } = workspace;
    public ExecutorOptions Options { get; } = options;
    public Redactor Redactor { get; } = new([.. job.Secrets.Values, job.Repository.Token, options.LiteLlm.ApiKey]);

    /// <summary>The executor's own (diagnostic) log, as opposed to <see cref="Log"/>, which writes the job's log shown to users.</summary>
    public ILogger Logger { get; } = logger;

    /// <summary>What the job knows about itself (see <see cref="JobVariables"/>).</summary>
    public JobVariables Variables { get; } = variables;

    /// <summary>Substitutes <c>{{variables}}</c>; unknown ones are left in place and logged as a warning.</summary>
    public string Render(string text, IReadOnlyDictionary<string, string>? extra = null)
    {
        var result = Variables.Render(text, extra, out var unresolved);
        if (unresolved.Count > 0)
        {
            Log($"warning: unknown variable(s) left unchanged: {string.Join(", ", unresolved.Distinct().Select(n => "{{" + n + "}}"))}");
        }

        return result;
    }

    /// <summary>Writes <c>context.json</c> and <c>context.lua</c> into the workspace (outside the repository).</summary>
    public void WriteContextFiles(IReadOnlyDictionary<string, string>? extra = null)
    {
        File.WriteAllText(Path.Combine(Workspace, "context.json"), Variables.ToJson(extra));
        File.WriteAllText(Path.Combine(Workspace, "context.lua"), Variables.ToLua(extra));
    }

    /// <summary>Appends a (redacted) line to the job log.</summary>
    public void Log(string line)
    {
        line = Redactor.Redact(line);
        sink(line.Length > 8192 ? line[..8192] + "…" : line);
    }

    /// <summary>Restarts the job's timeout clock with a new limit.</summary>
    public void SetTimeout(TimeSpan timeout) => setTimeout(timeout);

    /// <summary>Environment for job processes: caller env, then secrets, then job identity (later wins), then <paramref name="extra"/>.</summary>
    public Dictionary<string, string?> BuildEnv(IReadOnlyDictionary<string, string>? taskEnv = null, IReadOnlyDictionary<string, string?>? extra = null)
    {
        var env = new Dictionary<string, string?>();
        foreach (var (k, v) in taskEnv ?? new Dictionary<string, string>())
        {
            env[k] = v;
        }

        foreach (var (k, v) in Job.Env)
        {
            env[k] = v;
        }

        foreach (var (k, v) in Job.Secrets)
        {
            env[k] = v;
        }

        foreach (var (k, v) in Variables.Snapshot())
        {
            env[JobVariables.EnvName(k)] = v;
        }

        env["JOB_CONTEXT_FILE"] = Path.Combine(Workspace, "context.json");
        env["JOB_CONTEXT_LUA"] = Path.Combine(Workspace, "context.lua");
        foreach (var (k, v) in extra ?? new Dictionary<string, string?>())
        {
            env[k] = v;
        }

        return env;
    }

    /// <summary>Runs a process, logging stdout/stderr, and returns its exit code and captured stdout.</summary>
    public Task<ProcessResult> RunProcessAsync(
        string fileName,
        IEnumerable<string> args,
        string workingDirectory,
        IReadOnlyDictionary<string, string?> env,
        CancellationToken ct,
        bool logStdout = true,
        Action<string>? onStdout = null) =>
        ProcessRunner.RunAsync(
            fileName,
            args,
            workingDirectory,
            env,
            line =>
            {
                if (onStdout is not null)
                {
                    onStdout(line);
                }
                else if (logStdout)
                {
                    Log(line);
                }
            },
            line => Log(line),
            Options.MaxOutputChars,
            Logger,
            ct);

    /// <summary>Resolves a path under <paramref name="root"/> and rejects anything that escapes it.</summary>
    public static string ResolveInside(string root, string relative)
    {
        var rootFull = Path.GetFullPath(root);
        var full = Path.GetFullPath(Path.Combine(rootFull, relative));
        if (full != rootFull && !full.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Path '{relative}' escapes the repository.");
        }

        return full;
    }
}
