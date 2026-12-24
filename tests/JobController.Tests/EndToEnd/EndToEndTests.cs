using System.Diagnostics;
using JobController.Abstractions;
using JobController.Contracts.Executors;
using JobController.Contracts.Jobs;
using JobExecutor;
using JobExecutor.Configuration;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace JobController.Tests.EndToEnd;

/// <summary>A real controller (Kestrel) and real executors polling it, running tasks from a local git repository.</summary>
public sealed class EndToEndTests : IAsyncLifetime
{
    private const string Token = "e2e-token";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "jc-e2e-" + Guid.NewGuid().ToString("N"));
    private readonly List<IHost> _executors = [];
    private WebApplication _controllerHost = null!;
    private IJobController _jobs = null!;
    private string _url = "";
    private string _repo = "";

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_root);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddJobController(o => o.RegistrationToken = Token);
        _controllerHost = builder.Build();
        _controllerHost.MapJobControllerExecutorEndpoints("/executor-api");
        _controllerHost.MapJobControllerApi("/api");
        await _controllerHost.StartAsync();
        _url = _controllerHost.Urls.First();
        _jobs = _controllerHost.Services.GetRequiredService<IJobController>();

        _repo = CreateRepo();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _executors)
        {
            await host.StopAsync();
            host.Dispose();
        }

        await _controllerHost.StopAsync();
        await _controllerHost.DisposeAsync();
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private async Task<IHost> StartExecutor(string name, int parallel = 2, string[]? tags = null, string openCode = "opencode", Action<ExecutorOptions>? configure = null)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddJobExecutor(o =>
        {
            o.ControllerUrl = _url + "/executor-api";
            o.RegistrationToken = Token;
            o.Name = name;
            o.MaxParallelTasks = parallel;
            o.Tags = tags ?? [];
            o.WorkRoot = Path.Combine(_root, "work-" + name);
            o.PollIntervalSeconds = 1;
            o.LongPollSeconds = 5;
            o.LogFlushMilliseconds = 100;
            o.OpenCodePath = openCode;
            configure?.Invoke(o);
        });
        var host = builder.Build();
        await host.StartAsync();
        _executors.Add(host);
        return host;
    }

    private string CreateRepo()
    {
        var dir = Path.Combine(_root, "repo");
        Write(dir, "hello/task.yaml", "name: hello\nruntime: bash\nentry: run.sh\nargs: [world]\nenv:\n  GREETING: hi\n");
        Write(dir, "hello/run.sh", "echo \"$GREETING $1 from $JOB_NAME\"\necho \"secret=$MY_SECRET\"\n");
        Write(dir, "py/task.yaml", "runtime: python\nentry: main.py\n");
        Write(dir, "py/main.py", "import sys\nprint('py ok', sys.version_info[0])\n");
        Write(dir, "lua/task.yaml", "runtime: lua\nentry: main.lua\nargs: [x]\n");
        Write(dir, "lua/main.lua", "print('lua ok ' .. arg[1])\n");
        Write(dir, "ctx/task.yaml", "runtime: python\nentry: main.py\nargs: ['--date={{started_date}}', '--by={{trigger}}']\nenv:\n  REGION: '{{meta.region}}'\n");
        Write(dir, "ctx/main.py", "import os, sys\nfrom jobcontext import ctx\nprint('env', os.environ['JOB_EXECUTOR_NAME'], os.environ['JOB_TRIGGER'], os.environ['JOB_META_REGION'], os.environ['REGION'])\nprint('file', ctx.executor_name, ctx['task_name'], ctx.task_runtime, ctx.task_path, ctx.meta['ticket'], len(ctx.commit_sha), ctx.commit_subject)\nprint('args', *sys.argv[1:])\n");
        Write(dir, "fail/task.yaml", "runtime: bash\nentry: run.sh\n");
        Write(dir, "fail/run.sh", "echo boom >&2\nexit 3\n");
        Write(dir, "slow/task.yaml", "runtime: bash\nentry: run.sh\n");
        Write(dir, "slow/run.sh", "echo started\nsleep 60\n");
        Write(dir, "setup/task.yaml", "runtime: bash\nentry: run.sh\nsetup:\n  - echo prepared > prepared.txt\n");
        Write(dir, "setup/run.sh", "cat prepared.txt\n");
        Write(dir, "notes.txt", "original\n");
        Git(dir, "init", "-q", "-b", "main");
        Git(dir, "add", ".");
        Git(dir, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "init");
        return dir;
    }

    private static void Write(string root, string rel, string content)
    {
        var path = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static void Git(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        using var p = Process.Start(psi)!;
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {p.StandardError.ReadToEnd()}");
    }

    private JobSubmission TaskJob(string path, Dictionary<string, string>? secrets = null, string[]? tags = null, int? timeout = null) => new()
    {
        Name = path,
        Repository = new RepositorySpec { Url = _repo },
        Task = new TaskSpec { Path = path },
        Secrets = secrets ?? [],
        Tags = [.. tags ?? []],
        TimeoutSeconds = timeout,
    };

    private async Task<JobInfo> Finish(JobInfo job)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var done = await _jobs.WaitForCompletionAsync(job.Id, cts.Token);
        return done;
    }

    [Fact]
    public async Task Bash_task_runs_with_env_args_and_redacted_secrets()
    {
        await StartExecutor("e1");
        var job = await Finish(await _jobs.SubmitAsync(TaskJob("hello", secrets: new() { ["MY_SECRET"] = "s3cr3t-value" })));

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal(0, job.Result!.ExitCode);
        Assert.Contains("hi world from hello", job.Result.Output);
        Assert.Contains("secret=***", job.Result.Output);
        Assert.DoesNotContain("s3cr3t-value", job.Result.Output);
        var logs = string.Join('\n', (await _jobs.GetLogsAsync(job.Id))!.Lines);
        Assert.Contains("hi world from hello", logs);
        Assert.DoesNotContain("s3cr3t-value", logs);
        Assert.Equal("e1", job.ExecutorName);
    }

    [Fact]
    public async Task Python_task_and_setup_commands_run()
    {
        await StartExecutor("e1");
        var py = await Finish(await _jobs.SubmitAsync(TaskJob("py")));
        Assert.Equal(JobState.Succeeded, py.State);
        Assert.Contains("py ok 3", py.Result!.Output);

        var setup = await Finish(await _jobs.SubmitAsync(TaskJob("setup")));
        Assert.Equal(JobState.Succeeded, setup.State);
        Assert.Contains("prepared", setup.Result!.Output);
    }

    [Fact]
    public async Task Lua_task_runs()
    {
        Assert.SkipUnless(File.Exists("/usr/bin/lua") || File.Exists("/usr/local/bin/lua"), "lua is not installed");
        await StartExecutor("e1");
        var job = await Finish(await _jobs.SubmitAsync(TaskJob("lua")));
        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Contains("lua ok x", job.Result!.Output);
    }

    [Fact]
    public async Task Tasks_receive_context_as_env_file_helper_and_templated_args()
    {
        await StartExecutor("ctx-exec");
        var job = await Finish(await _jobs.SubmitAsync(new JobSubmission
        {
            Name = "ctx-job",
            Repository = new RepositorySpec { Url = _repo },
            Task = new TaskSpec { Path = "ctx" },
            Trigger = "unit-test",
            SubmittedBy = "tests",
            Metadata = { ["region"] = "eu", ["ticket"] = "T-9" },
        }));

        Assert.Equal(JobState.Succeeded, job.State);
        var lines = job.Result!.Output!.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("env ctx-exec unit-test eu eu", lines[0]);
        Assert.Equal("file ctx-exec ctx-job python ctx T-9 40 init", lines[1]);
        Assert.Equal($"args --date={DateTime.UtcNow:yyyy-MM-dd} --by=unit-test", lines[2]);
        Assert.Equal("unit-test", job.Trigger);
        Assert.Equal("T-9", job.Metadata["ticket"]);
    }

    [Fact]
    public async Task Failing_task_reports_exit_code_and_logs()
    {
        await StartExecutor("e1");
        var job = await Finish(await _jobs.SubmitAsync(TaskJob("fail")));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal(3, job.Result!.ExitCode);
        Assert.Contains("boom", string.Join('\n', (await _jobs.GetLogsAsync(job.Id))!.Lines));
    }

    [Fact]
    public async Task Missing_task_folder_fails_with_a_clear_error()
    {
        await StartExecutor("e1");
        var job = await Finish(await _jobs.SubmitAsync(TaskJob("nope")));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("task.yaml", job.Error);
    }

    [Fact]
    public async Task Path_traversal_is_rejected()
    {
        await StartExecutor("e1");
        var job = await Finish(await _jobs.SubmitAsync(TaskJob("../..")));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Contains("escapes", job.Error);
    }

    [Fact]
    public async Task Timeout_stops_the_job()
    {
        await StartExecutor("e1");
        var job = await Finish(await _jobs.SubmitAsync(TaskJob("slow", timeout: 2)));
        Assert.Equal(JobState.TimedOut, job.State);
    }

    [Fact]
    public async Task Cancelling_a_running_job_kills_it()
    {
        await StartExecutor("e1");
        var job = await _jobs.SubmitAsync(TaskJob("slow"));
        await WaitUntil(async () => (await _jobs.GetJobAsync(job.Id))!.State == JobState.Running);
        await _jobs.CancelAsync(job.Id);
        Assert.Equal(JobState.Cancelled, (await Finish(job)).State);
    }

    [Fact]
    public async Task Ai_job_is_routed_through_litellm()
    {
        var fake = Path.Combine(_root, "fake-litellm.sh");
        File.WriteAllText(fake, """
            #!/bin/bash
            echo "$@" > args.txt
            echo "$OPENCODE_CONFIG_CONTENT" > config.json
            echo "key=$LITELLM_API_KEY" > key.txt
            echo '{"type":"text","part":{"type":"text","text":"{\"ok\":true}"}}'
            """);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await StartExecutor("ai", openCode: fake, configure: o =>
        {
            o.LiteLlm = new LiteLlmOptions { Url = "http://litellm:4000", ApiKey = "sk-litellm-secret", DefaultModel = "gpt-4o" };
        });
        var job = await Finish(await _jobs.SubmitAsync(new JobSubmission
        {
            Kind = JobKind.Ai,
            Repository = new RepositorySpec { Url = _repo },
            Ai = new AiSpec { Prompt = "hi" },
        }));

        Assert.Equal(JobState.Succeeded, job.State);
        var diff = job.Result!.Diff!;
        Assert.Contains("--model litellm/gpt-4o", diff);
        Assert.Contains("\"baseURL\":\"http://litellm:4000/v1\"", diff);
        Assert.Contains("{env:LITELLM_API_KEY}", diff);
        Assert.Contains("key=***", diff);
        Assert.DoesNotContain("sk-litellm-secret", diff);
    }

    [Fact]
    public void Docker_secret_files_map_onto_executor_settings()
    {
        var dir = Path.Combine(_root, "secrets");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Executor__LiteLlm__ApiKey"), "sk-from-file\n");
        var config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddKeyPerFile(dir, optional: false).Build();
        var options = new ExecutorOptions();
        config.GetSection("Executor").Bind(options);
        Assert.Equal("sk-from-file", options.LiteLlm.ApiKey);
    }

    private string FakeOpenCode(string name, string body)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, "#!/bin/bash\n" + body);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    private JobSubmission AiJob(AiSpec ai, Dictionary<string, string>? env = null) => new()
    {
        Kind = JobKind.Ai,
        Repository = new RepositorySpec { Url = _repo },
        Ai = ai,
        Env = env ?? [],
    };

    // Emits a JSON answer containing the first line of the prompt; flaky variants are driven by a per-prompt counter file.
    private const string EchoScript = """
        prompt="$(printf '%s' "${@: -1}" | head -1)"
        key="$(printf '%s' "$prompt" | cksum | cut -d' ' -f1)"
        n=$(( $(cat "$COUNTERS/$key" 2>/dev/null || echo 0) + 1 )); echo $n > "$COUNTERS/$key"
        echo "$prompt" > "touched-$key.txt"
        case "$prompt" in
          flaky*) [ $n -lt 2 ] && { echo '{"type":"text","part":{"type":"text","text":"sorry, no json here"}}'; exit 0; } ;;
          crashy*) [ $n -lt 2 ] && { echo boom >&2; exit 1; } ;;
          hopeless*) echo '{"type":"text","part":{"type":"text","text":"garbage {"}}'; exit 0 ;;
        esac
        printf '{"type":"text","part":{"type":"text","text":"{\\"answer\\":\\"%s\\",\\"call\\":%s}"}}\n' "$prompt" "$n"
        """;

    [Fact]
    public async Task Multiple_prompts_run_against_one_repo_and_all_responses_are_reported()
    {
        var counters = Directory.CreateDirectory(Path.Combine(_root, "counters1")).FullName;
        await StartExecutor("ai", openCode: FakeOpenCode("fake-multi.sh", EchoScript), configure: o => o.Ai.MaxParallelPrompts = 2);
        var job = await Finish(await _jobs.SubmitAsync(AiJob(
            new AiSpec
            {
                Prompt = "first",
                Prompts = [new AiPrompt { Name = "second-one", Prompt = "second" }, new AiPrompt { Prompt = "third" }],
            },
            new() { ["COUNTERS"] = counters })));

        Assert.Equal(JobState.Succeeded, job.State);
        var responses = job.Result!.Responses!;
        Assert.Equal(["prompt-1", "second-one", "prompt-3"], responses.Select(r => r.Name));
        Assert.Equal(["first", "second", "third"], responses.Select(r => r.Json!.Value.GetProperty("answer").GetString()));
        Assert.All(responses, r => Assert.Equal(1, r.Attempts));
        // Each prompt had its own checkout: a prompt only sees its own file in the diff.
        Assert.All(responses, r => Assert.Equal(1, r.Diff!.Split("diff --git").Length - 1));
        Assert.Null(job.Result.Json); // top-level shortcut is for single-prompt jobs only
    }

    [Fact]
    public async Task Prompt_placeholders_are_replaced_with_job_context()
    {
        var fake = FakeOpenCode("fake-ctx.sh", """
            prompt="${@: -1}"
            esc="${prompt//\"/\\\"}"
            printf '{"type":"text","part":{"type":"text","text":"{\\"echo\\":\\"%s\\"}"}}\n' "$esc"
            """);
        await StartExecutor("prompt-exec", openCode: fake);
        var job = await Finish(await _jobs.SubmitAsync(new JobSubmission
        {
            Kind = JobKind.Ai,
            Name = "nightly-review",
            Repository = new RepositorySpec { Url = _repo },
            Trigger = "schedule",
            Metadata = { ["team"] = "core" },
            Ai = new AiSpec
            {
                Prompts =
                [
                    new AiPrompt { Name = "a", Prompt = "{{job_name}} on {{started_date}} by {{executor_name}} ({{trigger}}/{{meta.team}}) {{prompt_name}} {{prompt_index}}/{{prompt_count}} try {{prompt_attempt}} sha={{commit_short}} {{nope}} {{x|dflt}}" },
                    new AiPrompt { Name = "b", Prompt = "plain" },
                ],
            },
        }));

        Assert.Equal(JobState.Succeeded, job.State);
        var a = job.Result!.Responses![0];
        var echo = a.Json!.Value.GetProperty("echo").GetString()!;
        Assert.Equal(a.RenderedPrompt, echo);
        Assert.Matches($@"^nightly-review on {DateTime.UtcNow:yyyy-MM-dd} by prompt-exec \(schedule/core\) a 1/2 try 1 sha=[0-9a-f]{{8}} \{{\{{nope\}}\}} dflt$", echo);
        Assert.Null(job.Result.Responses[1].RenderedPrompt); // nothing to substitute
        Assert.Contains("{{started_date}}", a.Prompt); // the original template is preserved
    }

    [Fact]
    public async Task Prompts_that_fail_or_return_garbage_are_retried()
    {
        var counters = Directory.CreateDirectory(Path.Combine(_root, "counters2")).FullName;
        await StartExecutor("ai", openCode: FakeOpenCode("fake-retry.sh", EchoScript), configure: o => o.Ai.RetryDelaySeconds = 0);
        var job = await Finish(await _jobs.SubmitAsync(AiJob(
            new AiSpec { Prompts = [new AiPrompt { Prompt = "flaky one" }, new AiPrompt { Prompt = "crashy one" }, new AiPrompt { Prompt = "fine" }] },
            new() { ["COUNTERS"] = counters })));

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal([2, 2, 1], job.Result!.Responses!.Select(r => r.Attempts));
        Assert.All(job.Result.Responses!, r => Assert.True(r.Succeeded));
    }

    [Fact]
    public async Task A_prompt_that_never_succeeds_fails_the_job_but_keeps_the_other_responses()
    {
        var counters = Directory.CreateDirectory(Path.Combine(_root, "counters3")).FullName;
        await StartExecutor("ai", openCode: FakeOpenCode("fake-hopeless.sh", EchoScript), configure: o => o.Ai.RetryDelaySeconds = 0);
        var job = await Finish(await _jobs.SubmitAsync(AiJob(
            new AiSpec { MaxAttempts = 3, Prompts = [new AiPrompt { Prompt = "hopeless case" }, new AiPrompt { Prompt = "fine" }] },
            new() { ["COUNTERS"] = counters })));

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("1 of 2 prompts failed.", job.Error);
        var bad = job.Result!.Responses![0];
        Assert.False(bad.Succeeded);
        Assert.Equal(3, bad.Attempts);
        Assert.Contains("not valid JSON", bad.Error);
        Assert.Equal("garbage {", bad.Output);
        Assert.True(job.Result.Responses[1].Succeeded);
    }

    [Fact]
    public async Task A_prompt_attempt_that_exceeds_its_timeout_is_killed_and_retried()
    {
        await StartExecutor("ai", openCode: FakeOpenCode("fake-sleepy.sh", "sleep 30\n"), configure: o => o.Ai.RetryDelaySeconds = 0);
        var started = Stopwatch.GetTimestamp();
        var job = await Finish(await _jobs.SubmitAsync(AiJob(new AiSpec { Prompt = "slow", MaxAttempts = 2, PromptTimeoutSeconds = 1 })));

        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal(2, job.Result!.Responses![0].Attempts);
        Assert.Contains("Timed out after 1s", job.Error);
        Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromSeconds(20));
    }

    [Fact]
    public async Task Runtime_specific_timeout_kills_a_task()
    {
        await StartExecutor("e1", configure: o => o.RuntimeTimeoutSeconds["bash"] = 2);
        var job = await Finish(await _jobs.SubmitAsync(TaskJob("slow")));
        Assert.Equal(JobState.TimedOut, job.State);
    }

    [Fact]
    public async Task Max_timeout_caps_what_a_job_asks_for()
    {
        await StartExecutor("e1", configure: o => o.MaxTimeoutSeconds = 2);
        var job = await Finish(await _jobs.SubmitAsync(TaskJob("slow", timeout: 3600)));
        Assert.Equal(JobState.TimedOut, job.State);
    }

    [Fact]
    public async Task The_whole_ai_job_timeout_stops_all_prompts()
    {
        await StartExecutor("ai", openCode: FakeOpenCode("fake-sleepy2.sh", "sleep 30\n"), configure: o => o.RuntimeTimeoutSeconds["ai"] = 2);
        var job = await Finish(await _jobs.SubmitAsync(AiJob(new AiSpec { Prompts = [new AiPrompt { Prompt = "a" }, new AiPrompt { Prompt = "b" }], MaxAttempts = 5 })));
        Assert.Equal(JobState.TimedOut, job.State);
    }

    [Fact]
    public async Task Ai_job_fails_when_the_response_is_not_json()
    {
        var fake = Path.Combine(_root, "fake-prose.sh");
        File.WriteAllText(fake, "#!/bin/bash\necho '{\"type\":\"text\",\"part\":{\"type\":\"text\",\"text\":\"just prose\"}}'\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await StartExecutor("ai", openCode: fake, configure: o => o.Ai.RetryDelaySeconds = 0);
        var job = await Finish(await _jobs.SubmitAsync(new JobSubmission
        {
            Kind = JobKind.Ai,
            Repository = new RepositorySpec { Url = _repo },
            Ai = new AiSpec { Prompt = "x", MaxAttempts = 2 },
        }));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("just prose", job.Result!.Output);
        Assert.Equal(2, job.Result.Responses![0].Attempts);
        Assert.Contains("not valid JSON", job.Error);
    }

    [Fact]
    public async Task Executor_status_is_visible_and_tags_route_jobs()
    {
        await StartExecutor("plain", tags: ["python"]);
        await StartExecutor("gpu", tags: ["python", "gpu"]);
        await WaitUntil(async () => (await _jobs.GetExecutorsAsync()).Count == 2);

        var job = await Finish(await _jobs.SubmitAsync(TaskJob("hello", tags: ["gpu"])));
        Assert.Equal("gpu", job.ExecutorName);
        var executors = await _jobs.GetExecutorsAsync();
        Assert.All(executors, e => Assert.Equal(ExecutorState.Online, e.State));
        Assert.Equal(2, executors.Count);
    }

    [Fact]
    public async Task Work_is_spread_across_executors()
    {
        await StartExecutor("a", parallel: 4);
        await StartExecutor("b", parallel: 4);
        await WaitUntil(async () => (await _jobs.GetExecutorsAsync()).Count == 2);

        var jobs = new List<JobInfo>();
        for (var i = 0; i < 4; i++)
        {
            jobs.Add(await _jobs.SubmitAsync(TaskJob("slow", timeout: 3)));
        }

        await WaitUntil(async () => (await _jobs.ListJobsAsync(new JobFilter { State = JobState.Running })).Count == 4);
        var running = await _jobs.ListJobsAsync(new JobFilter { State = JobState.Running });
        Assert.Equal(2, running.Count(j => j.ExecutorName == "a"));
        Assert.Equal(2, running.Count(j => j.ExecutorName == "b"));
        foreach (var job in jobs)
        {
            await _jobs.CancelAsync(job.Id);
        }
    }

    [Fact]
    public async Task Ai_job_runs_opencode_in_the_clone_and_returns_response_and_diff()
    {
        var fake = Path.Combine(_root, "fake-opencode.sh");
        File.WriteAllText(fake, """
            #!/bin/bash
            [ "$2" = "--format" ] && [ "$3" = "json" ] || { echo not-json-mode >&2; exit 9; }
            prompt="${@: -1}"
            echo "changed by ai" >> notes.txt
            echo '{"type":"step_start","part":{"type":"step-start"}}'
            echo '{"type":"tool_use","part":{"type":"tool","tool":"edit"}}'
            echo '{"type":"text","part":{"type":"text","text":"working on it"}}'
            body="{\\\"summary\\\":\\\"$prompt\\\",\\\"key\\\":\\\"$FAKE_KEY\\\"}"
            printf '{"type":"text","part":{"type":"text","text":"```json\\n%s\\n```"}}\n' "$body"
            """);
        Assert.SkipWhen(OperatingSystem.IsWindows(), "needs a shell script");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await StartExecutor("ai", openCode: fake);

        var job = await Finish(await _jobs.SubmitAsync(new JobSubmission
        {
            Kind = JobKind.Ai,
            Repository = new RepositorySpec { Url = _repo, Ref = "main" },
            Ai = new AiSpec { Prompt = "summarise this repo", Model = "anthropic/test" },
            Secrets = new() { ["FAKE_KEY"] = "key-12345" },
        }));

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Equal("summarise this repo", job.Result!.Json!.Value.GetProperty("summary").GetString());
        Assert.Equal("***", job.Result.Json.Value.GetProperty("key").GetString());
        Assert.Contains("+changed by ai", job.Result.Diff);
        Assert.Contains("notes.txt", job.Result.Diff);
    }

    private static async Task WaitUntil(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for condition.");
            await Task.Delay(100);
        }
    }
}
