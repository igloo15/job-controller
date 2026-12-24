using System.Globalization;
using JobController.Contracts.Jobs;
using JobExecutor.Configuration;
using JobExecutor.Execution;
using YamlDotNet.Core;

namespace JobExecutor.Handlers.Tasks;

/// <summary>Clones the repository and runs the task folder described by its <c>task.yaml</c>.</summary>
public sealed class TaskJobHandler(ILogger<TaskJobHandler> logger) : IJobHandler
{
    public JobKind Kind => JobKind.Task;

    public async Task<JobOutcome> RunAsync(JobContext ctx, CancellationToken ct)
    {
        var repoDir = Path.Combine(ctx.Workspace, "repo");
        await GitWorkspace.CloneAsync(ctx, repoDir, ct);

        var taskDir = JobContext.ResolveInside(repoDir, ctx.Job.Task?.Path is { Length: > 0 } p ? p : ".");
        var yamlPath = Path.Combine(taskDir, "task.yaml");
        if (!File.Exists(yamlPath))
        {
            return new JobOutcome(JobState.Failed, Error: $"No task.yaml found in '{Path.GetRelativePath(repoDir, taskDir)}'.");
        }

        TaskDefinition def;
        try
        {
            def = TaskDefinition.Parse(await File.ReadAllTextAsync(yamlPath, ct));
        }
        catch (Exception ex) when (ex is InvalidOperationException or YamlException)
        {
            logger.LogWarning(ex, "Job {JobId}: invalid task.yaml in {Path}.", ctx.JobId, yamlPath);
            return new JobOutcome(JobState.Failed, Error: ex.Message);
        }

        ctx.Variables.Set("task_name", def.Name ?? ctx.Name);
        ctx.Variables.Set("task_path", Path.GetRelativePath(repoDir, taskDir).Replace('\\', '/'));
        ctx.Variables.Set("task_runtime", def.Runtime);

        // The clock restarts here, after the clone, with the most specific limit that applies.
        var timeout = TimeoutPolicy.Resolve(ctx.Options, ctx.Job.TimeoutSeconds, def.TimeoutSeconds, def.Runtime);
        ctx.SetTimeout(timeout);
        ctx.Log($"Timeout: {timeout.TotalSeconds:0}s");
        ctx.Variables.Set("job_timeout_seconds", timeout.TotalSeconds.ToString("0", CultureInfo.InvariantCulture));
        ctx.WriteContextFiles();

        // {{variables}} may be used in args and env values (passed as argv/environment, never through a shell).
        def.Args = [.. def.Args.Select(a => ctx.Render(a))];
        def.Env = def.Env.ToDictionary(kv => kv.Key, kv => ctx.Render(kv.Value));

        var env = ctx.BuildEnv(def.Env, ContextHelperEnv());
        foreach (var command in def.Setup)
        {
            ctx.Log($"$ {command}");
            var setup = await ctx.RunProcessAsync("bash", ["-c", command], taskDir, env, ct);
            if (setup.ExitCode != 0)
            {
                return new JobOutcome(JobState.Failed, new JobResult { ExitCode = setup.ExitCode }, $"Setup command failed with exit code {setup.ExitCode}: {command}");
            }
        }

        var (file, args) = def.BuildCommand();
        ctx.Log($"Running {def.Runtime} task '{def.Name ?? ctx.Name}'");
        var result = await ctx.RunProcessAsync(file, args, taskDir, env, ct);
        var jobResult = new JobResult { ExitCode = result.ExitCode, Output = ctx.Redactor.Redact(result.Stdout) };
        return result.ExitCode == 0
            ? new JobOutcome(JobState.Succeeded, jobResult)
            : new JobOutcome(JobState.Failed, jobResult, $"Task exited with code {result.ExitCode}.");
    }

    /// <summary>Makes <c>jobcontext</c> importable from Python (<c>from jobcontext import ctx</c>) and Node (<c>require('jobcontext')</c>).</summary>
    private static Dictionary<string, string?> ContextHelperEnv()
    {
        var helpers = Path.Combine(AppContext.BaseDirectory, "Helpers");
        if (!Directory.Exists(helpers))
        {
            return [];
        }

        return new()
        {
            ["PYTHONPATH"] = Prepend(helpers, Environment.GetEnvironmentVariable("PYTHONPATH")),
            ["NODE_PATH"] = Prepend(helpers, Environment.GetEnvironmentVariable("NODE_PATH")),
        };
    }

    private static string Prepend(string dir, string? existing) =>
        string.IsNullOrEmpty(existing) ? dir : dir + Path.PathSeparator + existing;
}
