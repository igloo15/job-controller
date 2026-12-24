using JobController.Balancing;
using JobController.Contracts.Executors;
using JobController.Contracts.Jobs;
using JobController.Contracts.Protocol;
using JobController.Services;
using JobController.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace JobController.Tests.Controller;

internal sealed class TestTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

public class ControllerTests
{
    private readonly TestTime _time = new();

    private JobControllerService Create(Action<JobControllerOptions>? configure = null)
    {
        var options = new JobControllerOptions { RegistrationToken = "reg" };
        configure?.Invoke(options);
        return new JobControllerService(Options.Create(options), new InMemoryJobStore(), new LeastLoadedLoadBalancer(), _time, NullLogger<JobControllerService>.Instance);
    }

    private static JobSubmission Job(string name = "j", int priority = 0, params string[] tags) => new()
    {
        Name = name,
        Repository = new RepositorySpec { Url = "https://example.com/r.git" },
        Priority = priority,
        Tags = [.. tags],
    };

    private static async Task<RegisterResponse> Register(JobControllerService c, string name, int capacity = 2, params string[] tags) =>
        (await c.RegisterAsync(new RegisterRequest { RegistrationToken = "reg", Name = name, Capacity = capacity, Tags = [.. tags] }, default))!;

    private static PollRequest Poll(int capacity = 2, bool accepting = true, IEnumerable<Guid>? running = null, params string[] tags) => new()
    {
        Capacity = capacity,
        Accepting = accepting,
        Tags = [.. tags],
        Running = [.. (running ?? []).Select(id => new RunningJobStatus { JobId = id, State = JobState.Running })],
    };

    [Fact]
    public async Task Registration_requires_the_token()
    {
        using var c = Create();
        Assert.Null(await c.RegisterAsync(new RegisterRequest { RegistrationToken = "nope", Name = "x" }, default));
        Assert.NotNull(await Register(c, "x"));
    }

    [Fact]
    public async Task Registration_is_refused_when_no_token_is_configured()
    {
        using var c = Create(o => o.RegistrationToken = null);
        Assert.Null(await c.RegisterAsync(new RegisterRequest { RegistrationToken = "", Name = "x" }, default));
    }

    [Fact]
    public async Task Submit_validates()
    {
        using var c = Create();
        await Assert.ThrowsAsync<ArgumentException>(() => c.SubmitAsync(new JobSubmission { Kind = JobKind.Ai, Repository = new RepositorySpec { Url = "u" } }));
        await Assert.ThrowsAsync<ArgumentException>(() => c.SubmitAsync(new JobSubmission { Repository = new RepositorySpec { Url = "" } }));
    }

    [Fact]
    public async Task Ai_jobs_accept_several_prompts_and_reject_empty_ones()
    {
        using var c = Create();
        var repo = new RepositorySpec { Url = "u" };
        var job = await c.SubmitAsync(new JobSubmission { Kind = JobKind.Ai, Repository = repo, Ai = new AiSpec { Prompts = [new AiPrompt { Prompt = "a" }, new AiPrompt { Prompt = "b" }] } });
        Assert.Equal("ai: 2 prompts", job.Name);
        await Assert.ThrowsAsync<ArgumentException>(() => c.SubmitAsync(new JobSubmission { Kind = JobKind.Ai, Repository = repo, Ai = new AiSpec { Prompts = [new AiPrompt { Prompt = " " }] } }));
        await Assert.ThrowsAsync<ArgumentException>(() => c.SubmitAsync(new JobSubmission { Kind = JobKind.Ai, Repository = repo, Ai = new AiSpec { Prompt = "a", MaxAttempts = 0 } }));
    }

    [Fact]
    public async Task Poll_with_unknown_token_is_rejected()
    {
        using var c = Create();
        Assert.Null(await c.PollAsync("bogus", Poll(), default));
    }

    [Fact]
    public async Task Poll_with_no_work_returns_empty()
    {
        using var c = Create();
        var e = await Register(c, "a");
        var response = await c.PollAsync(e.Token, Poll(), default);
        Assert.Empty(response!.Jobs);
    }

    [Fact]
    public async Task Higher_priority_jobs_are_dispatched_first_and_capacity_is_respected()
    {
        using var c = Create();
        var low = await c.SubmitAsync(Job("low", 0));
        var high = await c.SubmitAsync(Job("high", 10));
        var mid = await c.SubmitAsync(Job("mid", 5));
        var e = await Register(c, "a", capacity: 2);

        var response = await c.PollAsync(e.Token, Poll(2), default);

        Assert.Equal([high.Id, mid.Id], response!.Jobs.Select(j => j.JobId));
        Assert.Equal(JobState.Queued, (await c.GetJobAsync(low.Id))!.State);
        Assert.Equal(JobState.Assigned, (await c.GetJobAsync(high.Id))!.State);

        // Full: nothing more is handed out even though a job is queued.
        Assert.Empty((await c.PollAsync(e.Token, Poll(2, running: [high.Id, mid.Id]), default))!.Jobs);
    }

    [Fact]
    public async Task Jobs_only_go_to_executors_with_the_required_tags()
    {
        using var c = Create();
        var job = await c.SubmitAsync(Job("needs-gpu", 0, "gpu"));
        var plain = await Register(c, "plain", tags: "python");
        var gpu = await Register(c, "gpu", tags: ["python", "GPU"]);

        Assert.Empty((await c.PollAsync(plain.Token, Poll(tags: "python"), default))!.Jobs);
        var response = await c.PollAsync(gpu.Token, Poll(tags: ["python", "GPU"]), default);
        Assert.Equal(job.Id, Assert.Single(response!.Jobs).JobId);
    }

    [Fact]
    public async Task Equally_loaded_executors_share_the_queue()
    {
        using var c = Create();
        for (var i = 0; i < 4; i++)
        {
            await c.SubmitAsync(Job($"j{i}"));
        }

        var a = await Register(c, "a", 4);
        var b = await Register(c, "b", 4);

        Assert.Equal(2, (await c.PollAsync(a.Token, Poll(4), default))!.Jobs.Count);
        Assert.Equal(2, (await c.PollAsync(b.Token, Poll(4), default))!.Jobs.Count);
    }

    [Fact]
    public async Task A_busier_executor_yields_to_an_idle_one()
    {
        using var c = Create();
        await c.SubmitAsync(Job("first"));
        var busy = await Register(c, "busy", 2);
        var idle = await Register(c, "idle", 2);
        var first = await c.PollAsync(busy.Token, Poll(2), default); // takes the only job
        Assert.Single(first!.Jobs);

        await c.SubmitAsync(Job("second"));
        Assert.Empty((await c.PollAsync(busy.Token, Poll(2, running: [first.Jobs[0].JobId]), default))!.Jobs);
        Assert.Single((await c.PollAsync(idle.Token, Poll(2), default))!.Jobs);
    }

    [Fact]
    public async Task Update_flow_reaches_success_with_logs_and_result()
    {
        using var c = Create();
        var job = await c.SubmitAsync(Job());
        var e = await Register(c, "a");
        await c.PollAsync(e.Token, Poll(), default);

        await c.UpdateJobAsync(e.Token, job.Id, new JobUpdate { State = JobState.Running, Logs = ["hello"] }, default);
        Assert.Equal(JobState.Running, (await c.GetJobAsync(job.Id))!.State);

        await c.UpdateJobAsync(e.Token, job.Id, new JobUpdate { State = JobState.Succeeded, Logs = ["bye"], Result = new JobResult { ExitCode = 0, Output = "ok" } }, default);
        var done = await c.WaitForCompletionAsync(job.Id);
        Assert.Equal(JobState.Succeeded, done.State);
        Assert.Equal("ok", done.Result!.Output);
        Assert.Equal("a", done.ExecutorName);
        Assert.Equal(["hello", "bye"], (await c.GetLogsAsync(job.Id))!.Lines);
        Assert.Equal(["bye"], (await c.GetLogsAsync(job.Id, 1))!.Lines);
    }

    [Fact]
    public async Task Another_executor_cannot_update_a_job()
    {
        using var c = Create();
        var job = await c.SubmitAsync(Job());
        var owner = await Register(c, "owner");
        var other = await Register(c, "other");
        await c.PollAsync(owner.Token, Poll(), default);

        Assert.Equal(UpdateOutcome.Conflict, await c.UpdateJobAsync(other.Token, job.Id, new JobUpdate { State = JobState.Succeeded }, default));
        Assert.Equal(UpdateOutcome.Unauthorized, await c.UpdateJobAsync("bogus", job.Id, new JobUpdate { State = JobState.Succeeded }, default));
    }

    [Fact]
    public async Task Cancelling_a_queued_job_finishes_it_immediately()
    {
        using var c = Create();
        var job = await c.SubmitAsync(Job());
        Assert.True(await c.CancelAsync(job.Id));
        Assert.Equal(JobState.Cancelled, (await c.GetJobAsync(job.Id))!.State);
        Assert.False(await c.CancelAsync(job.Id));
    }

    [Fact]
    public async Task Cancelling_a_running_job_tells_the_executor_on_its_next_poll()
    {
        using var c = Create();
        var job = await c.SubmitAsync(Job());
        var e = await Register(c, "a");
        await c.PollAsync(e.Token, Poll(), default);
        await c.UpdateJobAsync(e.Token, job.Id, new JobUpdate { State = JobState.Running }, default);

        Assert.True(await c.CancelAsync(job.Id));
        var response = await c.PollAsync(e.Token, Poll(running: [job.Id]), default);
        Assert.Equal([job.Id], response!.CancelJobIds);

        await c.UpdateJobAsync(e.Token, job.Id, new JobUpdate { State = JobState.Cancelled }, default);
        Assert.Equal(JobState.Cancelled, (await c.GetJobAsync(job.Id))!.State);
    }

    [Fact]
    public async Task Jobs_of_an_offline_executor_are_requeued_while_attempts_remain()
    {
        using var c = Create();
        var retry = await c.SubmitAsync(new JobSubmission { Name = "retry", Repository = new RepositorySpec { Url = "u" }, MaxAttempts = 2 });
        var once = await c.SubmitAsync(Job("once"));
        var e = await Register(c, "a", 4);
        await c.PollAsync(e.Token, Poll(4), default);

        _time.Advance(TimeSpan.FromMinutes(1));
        await c.SweepAsync(default);

        Assert.Equal(ExecutorState.Offline, (await c.GetExecutorsAsync()).Single().State);
        Assert.Equal(JobState.Queued, (await c.GetJobAsync(retry.Id))!.State);
        var failed = (await c.GetJobAsync(once.Id))!;
        Assert.Equal(JobState.Failed, failed.State);
        Assert.Contains("offline", failed.Error);
    }

    [Fact]
    public async Task A_job_an_executor_stops_reporting_is_treated_as_lost()
    {
        using var c = Create();
        var job = await c.SubmitAsync(Job());
        var e = await Register(c, "a");
        await c.PollAsync(e.Token, Poll(), default);

        // Within the grace period an unreported job is left alone...
        await c.PollAsync(e.Token, Poll(), default);
        Assert.Equal(JobState.Assigned, (await c.GetJobAsync(job.Id))!.State);

        // ...after it, the job is failed.
        _time.Advance(TimeSpan.FromMinutes(1));
        await c.PollAsync(e.Token, Poll(), default);
        Assert.Equal(JobState.Failed, (await c.GetJobAsync(job.Id))!.State);
    }

    [Fact]
    public async Task Long_poll_returns_as_soon_as_work_is_submitted()
    {
        using var c = Create();
        var e = await Register(c, "a");
        var poll = c.PollAsync(e.Token, new PollRequest { Capacity = 1, WaitSeconds = 20 }, default);
        await Task.Delay(100);
        Assert.False(poll.IsCompleted);

        var job = await c.SubmitAsync(Job());
        var response = await poll.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(job.Id, Assert.Single(response!.Jobs).JobId);
    }

    [Fact]
    public async Task Finished_jobs_are_pruned_after_retention()
    {
        using var c = Create(o => o.JobRetention = TimeSpan.FromHours(1));
        var job = await c.SubmitAsync(Job());
        await c.CancelAsync(job.Id);
        _time.Advance(TimeSpan.FromHours(2));
        await c.SweepAsync(default);
        Assert.Null(await c.GetJobAsync(job.Id));
    }
}
