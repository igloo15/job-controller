using JobController.Contracts.Jobs;
using JobController.Contracts.Protocol;
using JobExecutor.Configuration;
using JobExecutor.Execution;

namespace JobController.Tests.Executor;

public class JobVariablesTests
{
    private static JobVariables Create(JobSubmission? job = null)
    {
        job ??= new JobSubmission
        {
            Repository = new RepositorySpec { Url = "https://user:pw@example.com/r.git", Ref = "main" },
            Trigger = "webhook",
            SubmittedBy = "ci",
            Metadata = { ["region"] = "eu", ["ticket"] = "ABC-1" },
            Tags = ["python", "ai"],
        };
        return JobVariables.Create(
            new JobAssignment { JobId = Guid.Parse("11111111-1111-1111-1111-111111111111"), Attempt = 2, Name = "nightly", Job = job, CreatedAt = new DateTimeOffset(2026, 3, 4, 5, 6, 0, TimeSpan.Zero) },
            new ExecutorOptions { Name = "exec-7", Tags = ["python"] },
            Guid.Empty,
            new DateTimeOffset(2026, 3, 4, 5, 6, 37, TimeSpan.Zero),
            "/work/x",
            "/work/x/repo");
    }

    [Fact]
    public void Initial_variables_describe_the_job()
    {
        var v = Create().Snapshot();
        Assert.Equal("2026-03-04", v["started_date"]);
        Assert.Equal("05:06:37", v["started_time"]);
        Assert.Equal("2026-03-04T05:06:37Z", v["started_at"]);
        Assert.Equal("37", v["queued_seconds"]);
        Assert.Equal("nightly", v["job_name"]);
        Assert.Equal("2", v["job_attempt"]);
        Assert.Equal("exec-7", v["executor_name"]);
        Assert.Equal("webhook", v["trigger"]);
        Assert.Equal("eu", v["meta.region"]);
        Assert.Equal("python,ai", v["job_tags"]);
        Assert.DoesNotContain("pw", v["repo_url"]); // credentials never leak into prompts
    }

    [Fact]
    public void Placeholders_are_substituted_with_defaults_escapes_and_unknowns()
    {
        var v = Create();
        var text = v.Render("on {{started_date}} by {{ executor_name }} for {{meta.region}} {{TRIGGER}} {{nope|fallback}} \\{{started_date}} {{missing}}", null, out var unresolved);
        Assert.Equal("on 2026-03-04 by exec-7 for eu webhook fallback {{started_date}} {{missing}}", text);
        Assert.Equal(["missing"], unresolved);
    }

    [Fact]
    public void Extra_variables_win_and_substituted_values_are_not_rescanned()
    {
        var v = Create();
        v.Set("commit_subject", "fix {{started_date}} bug");
        Assert.Equal("fix {{started_date}} bug / 3", v.Render("{{commit_subject}} / {{prompt_attempt}}", new Dictionary<string, string> { ["prompt_attempt"] = "3" }, out _));
        Assert.Matches(@"^\d{4}-\d\d-\d\d$", v.Render("{{today}}", null, out _));
    }

    [Fact]
    public void Env_names_and_context_files()
    {
        Assert.Equal("JOB_STARTED_AT", JobVariables.EnvName("started_at"));
        Assert.Equal("JOB_ID", JobVariables.EnvName("job_id"));
        Assert.Equal("JOB_META_REGION", JobVariables.EnvName("meta.region"));

        var v = Create();
        var json = System.Text.Json.JsonElement.Parse(v.ToJson());
        Assert.Equal("eu", json.GetProperty("meta").GetProperty("region").GetString());
        Assert.Equal("exec-7", json.GetProperty("executor_name").GetString());
        var lua = v.ToLua();
        Assert.Contains("[\"executor_name\"] = \"exec-7\"", lua);
        Assert.Contains("[\"region\"] = \"eu\"", lua);
    }
}
