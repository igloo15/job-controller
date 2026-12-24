using System.Text;
using JobExecutor.Execution;

namespace JobExecutor.Handlers;

internal static class GitWorkspace
{
    /// <summary>Fetches exactly one commit (branch, tag, SHA or the default branch) into <paramref name="dir"/>.</summary>
    public static async Task CloneAsync(JobContext ctx, string dir, CancellationToken ct)
    {
        var repo = ctx.Job.Repository;
        Directory.CreateDirectory(dir);

        var env = new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0" };
        if (!string.IsNullOrEmpty(repo.Token))
        {
            var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{repo.Username ?? "git"}:{repo.Token}"));
            env["GIT_CONFIG_COUNT"] = "1";
            env["GIT_CONFIG_KEY_0"] = "http.extraHeader";
            env["GIT_CONFIG_VALUE_0"] = $"Authorization: Basic {basic}";
        }

        ctx.Log($"Cloning {repo.Url} @ {repo.Ref ?? "default branch"}");
        var git = ctx.Options.GitPath;
        await RunGitAsync(["init", "-q"]);
        await RunGitAsync(["remote", "add", "origin", repo.Url]);
        await RunGitAsync(["fetch", "-q", "--depth", "1", "origin", repo.Ref ?? "HEAD"]);
        await RunGitAsync(["checkout", "-q", "FETCH_HEAD"]);

        // Describe what was checked out, for job variables ({{commit_sha}} ...).
        var log = await ctx.RunProcessAsync(git, ["log", "-1", "--format=%H%x1f%an%x1f%aI%x1f%s"], dir, env, ct, logStdout: false);
        var parts = log.Stdout.TrimEnd().Split('\u001f');
        if (log.ExitCode == 0 && parts.Length == 4)
        {
            ctx.Variables.Set("commit_sha", parts[0]);
            ctx.Variables.Set("commit_short", parts[0][..Math.Min(8, parts[0].Length)]);
            ctx.Variables.Set("commit_author", parts[1]);
            ctx.Variables.Set("commit_date", parts[2]);
            ctx.Variables.Set("commit_subject", parts[3]);
        }
        else
        {
            ctx.Logger.LogWarning("Job {JobId}: could not read the checked-out commit (git log exit code {ExitCode}).", ctx.JobId, log.ExitCode);
        }

        async Task RunGitAsync(string[] args)
        {
            var result = await ctx.RunProcessAsync(git, args, dir, env, ct);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"git {args[0]} failed with exit code {result.ExitCode}.");
            }
        }
    }
}
