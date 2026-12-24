using System.Security.Cryptography;
using System.Text;
using JobController.Abstractions;
using JobController.Contracts.Executors;
using JobController.Contracts.Jobs;
using JobController.Contracts.Protocol;
using JobController.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.Services;

/// <summary>
/// The control plane: queues jobs, hands them to polling executors, and tracks job and executor state.
/// Implements <see cref="IJobController"/> for the host application; the executor protocol methods are used by the HTTP endpoints.
/// </summary>
public sealed class JobControllerService(
    IOptions<JobControllerOptions> options,
    IJobStore store,
    ILoadBalancer balancer,
    TimeProvider time,
    ILogger<JobControllerService> logger) : IJobController, IDisposable
{
    private readonly JobControllerOptions _options = options.Value;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<Guid, ExecutorRecord> _executors = [];
    private readonly Dictionary<string, Guid> _tokens = [];
    private readonly Signal _signal = new();

    public void Dispose() => _gate.Dispose();

    // ---------------------------------------------------------------- public API

    public async Task<JobInfo> SubmitAsync(JobSubmission submission, CancellationToken ct = default)
    {
        Validate(submission);
        var now = time.GetUtcNow();
        var record = new JobRecord
        {
            Id = Guid.NewGuid(),
            Submission = submission,
            Name = submission.Name ?? DefaultName(submission),
            State = JobState.Queued,
            CreatedAt = now,
            LastActivity = now,
        };

        await _gate.WaitAsync(ct);
        try
        {
            await store.AddAsync(record, ct);
        }
        finally
        {
            _gate.Release();
        }

        _signal.Pulse();
        return record.ToInfo(null);
    }

    public async Task<JobInfo?> GetJobAsync(Guid jobId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var record = await store.GetAsync(jobId, ct);
            return record?.ToInfo(ExecutorName(record.ExecutorId));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<JobInfo>> ListJobsAsync(JobFilter? filter = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var records = await store.ListAsync(filter?.State, filter?.ExecutorId, ct);
            return
            [
                .. records
                    .Where(r => filter?.Tag is null || r.Submission.Tags.Contains(filter.Tag, StringComparer.OrdinalIgnoreCase))
                    .OrderByDescending(r => r.CreatedAt)
                    .Select(r => r.ToInfo(ExecutorName(r.ExecutorId))),
            ];
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<JobLogPage?> GetLogsAsync(Guid jobId, int offset = 0, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var record = await store.GetAsync(jobId, ct);
            if (record is null)
            {
                return null;
            }

            offset = Math.Clamp(offset, 0, record.Logs.Count);
            return new JobLogPage { NextOffset = record.Logs.Count, Lines = record.Logs.GetRange(offset, record.Logs.Count - offset) };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> CancelAsync(Guid jobId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var record = await store.GetAsync(jobId, ct);
            if (record is null || record.State.IsTerminal())
            {
                return false;
            }

            if (record.State == JobState.Queued)
            {
                await FinishLockedAsync(record, JobState.Cancelled, "Cancelled before it started.", ct);
            }
            else
            {
                record.CancelRequested = true;
                await store.UpdateAsync(record, ct);
            }
        }
        finally
        {
            _gate.Release();
        }

        _signal.Pulse();
        return true;
    }

    public async Task<IReadOnlyList<ExecutorInfo>> GetExecutorsAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var active = await ActiveByExecutorAsync(ct);
            return [.. _executors.Values.OrderBy(e => e.Name).Select(e => ToInfo(e, active))];
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ExecutorInfo?> GetExecutorAsync(Guid executorId, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_executors.TryGetValue(executorId, out var executor))
            {
                return null;
            }

            return ToInfo(executor, await ActiveByExecutorAsync(ct));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<JobInfo> WaitForCompletionAsync(Guid jobId, CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            var job = await GetJobAsync(jobId, ct) ?? throw new KeyNotFoundException($"Job {jobId} not found.");
            if (job.State.IsTerminal())
            {
                return job;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), time, ct);
        }

        throw new OperationCanceledException(ct);
    }

    // ---------------------------------------------------------------- executor protocol

    internal async Task<RegisterResponse?> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        if (!_options.AllowUnauthenticatedRegistration)
        {
            if (string.IsNullOrEmpty(_options.RegistrationToken) || !FixedEquals(_options.RegistrationToken, request.RegistrationToken))
            {
                return null;
            }
        }

        var now = time.GetUtcNow();
        var executor = new ExecutorRecord
        {
            Id = Guid.NewGuid(),
            Token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('='),
            Name = request.Name,
            Capacity = Math.Max(1, request.Capacity),
            Tags = [.. request.Tags],
            Version = request.Version,
            RegisteredAt = now,
            LastSeen = now,
        };

        await _gate.WaitAsync(ct);
        try
        {
            _executors[executor.Id] = executor;
            _tokens[executor.Token] = executor.Id;
        }
        finally
        {
            _gate.Release();
        }

        logger.LogInformation("Executor {Name} ({Id}) registered with capacity {Capacity}.", executor.Name, executor.Id, executor.Capacity);
        _signal.Pulse();
        return new RegisterResponse { ExecutorId = executor.Id, Token = executor.Token };
    }

    /// <summary>Handles one executor poll. Returns null when the token is unknown.</summary>
    internal async Task<PollResponse?> PollAsync(string token, PollRequest request, CancellationToken ct)
    {
        var wait = TimeSpan.FromSeconds(Math.Clamp(request.WaitSeconds, 0, int.MaxValue));
        if (wait > _options.MaxLongPoll)
        {
            wait = _options.MaxLongPoll;
        }

        var deadline = time.GetUtcNow() + wait;
        var first = true;
        while (!ct.IsCancellationRequested)
        {
            // Take the signal snapshot before looking for work so a pulse between the check and the wait is not missed.
            var waiter = _signal.Current;

            PollResponse response;
            await _gate.WaitAsync(ct);
            try
            {
                if (!_tokens.TryGetValue(token, out var id) || !_executors.TryGetValue(id, out var executor))
                {
                    return null;
                }

                response = await PollLockedAsync(executor, request, first, ct);
            }
            finally
            {
                _gate.Release();
            }

            first = false;
            var remaining = deadline - time.GetUtcNow();
            if (response.Jobs.Count > 0 || response.CancelJobIds.Count > 0 || remaining <= TimeSpan.Zero || !request.Accepting)
            {
                return response;
            }

            await Signal.WaitAsync(waiter, remaining, ct);
        }

        throw new OperationCanceledException(ct);
    }

    internal async Task<UpdateOutcome> UpdateJobAsync(string token, Guid jobId, JobUpdate update, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (!_tokens.TryGetValue(token, out var executorId) || !_executors.TryGetValue(executorId, out var executor))
            {
                return UpdateOutcome.Unauthorized;
            }

            var record = await store.GetAsync(jobId, ct);
            if (record is null)
            {
                return UpdateOutcome.NotFound;
            }

            if (record.ExecutorId != executor.Id)
            {
                // Already re-queued, cancelled or finished elsewhere. A late update from a former owner is harmless.
                return record.State.IsTerminal() || record.State == JobState.Queued ? UpdateOutcome.Ok : UpdateOutcome.Conflict;
            }

            executor.LastSeen = time.GetUtcNow();
            AppendLogs(record, update.Logs);
            record.LastActivity = time.GetUtcNow();

            if (update.State == JobState.Running && record.State == JobState.Assigned)
            {
                record.State = JobState.Running;
                record.StartedAt ??= time.GetUtcNow();
            }
            else if (update.State.IsTerminal() && !record.State.IsTerminal())
            {
                record.Result = update.Result;
                await FinishLockedAsync(record, update.State, update.Error, ct);
                return UpdateOutcome.Ok;
            }

            await store.UpdateAsync(record, ct);
            return UpdateOutcome.Ok;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Marks silent executors offline, recovers their jobs and prunes old data. Called periodically.</summary>
    internal async Task SweepAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        var recovered = false;
        try
        {
            var now = time.GetUtcNow();
            foreach (var executor in _executors.Values.ToList())
            {
                if (executor.State == ExecutorState.Online && now - executor.LastSeen > _options.OfflineAfter)
                {
                    executor.State = ExecutorState.Offline;
                    logger.LogWarning("Executor {Name} ({Id}) went offline.", executor.Name, executor.Id);
                    foreach (var job in await store.ListAsync(executorId: executor.Id, ct: ct))
                    {
                        if (!job.State.IsTerminal())
                        {
                            await HandleLostLockedAsync(job, $"Executor '{executor.Name}' went offline.", ct);
                            recovered = true;
                        }
                    }
                }
                else if (executor.State == ExecutorState.Offline && now - executor.LastSeen > _options.ExecutorRetention)
                {
                    _executors.Remove(executor.Id);
                    _tokens.Remove(executor.Token);
                }
            }

            await store.RemoveFinishedBeforeAsync(now - _options.JobRetention, ct);
        }
        finally
        {
            _gate.Release();
        }

        if (recovered)
        {
            _signal.Pulse();
        }
    }

    // ---------------------------------------------------------------- internals (call with the gate held)

    private async Task<PollResponse> PollLockedAsync(ExecutorRecord executor, PollRequest request, bool first, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        executor.LastSeen = now;
        executor.State = ExecutorState.Online;
        executor.Accepting = request.Accepting;
        executor.Capacity = Math.Max(1, request.Capacity);
        executor.Tags = [.. request.Tags];

        var mine = (await store.ListAsync(executorId: executor.Id, ct: ct)).Where(j => !j.State.IsTerminal()).ToList();

        if (first)
        {
            var reported = request.Running.Select(r => r.JobId).ToHashSet();
            foreach (var job in mine.Where(j => !reported.Contains(j.Id) && now - j.LastActivity > _options.LostJobGrace).ToList())
            {
                await HandleLostLockedAsync(job, $"Executor '{executor.Name}' no longer reports this job.", ct);
                mine.Remove(job);
            }
        }

        var response = new PollResponse { CancelJobIds = [.. mine.Where(j => j.CancelRequested).Select(j => j.Id)] };
        var free = executor.Capacity - mine.Count;
        if (!request.Accepting || free <= 0)
        {
            return response;
        }

        var eligible = (await store.ListAsync(JobState.Queued, ct: ct))
            .Where(j => Matches(executor, j))
            .OrderByDescending(j => j.Submission.Priority)
            .ThenBy(j => j.CreatedAt)
            .ToList();
        if (eligible.Count == 0)
        {
            return response;
        }

        var active = await ActiveByExecutorAsync(ct);
        var competitors = _executors.Values
            .Where(e => e.Id != executor.Id && e.State == ExecutorState.Online && e.Accepting)
            .Select(e => ToInfo(e, active))
            .Where(i => i.RunningJobs < i.Capacity)
            .Where(i => eligible.Any(j => Matches(_executors[i.Id], j)))
            .ToList();

        var limit = Math.Min(free, balancer.GetAssignmentLimit(ToInfo(executor, active), eligible.Count, competitors));
        foreach (var job in eligible.Take(limit))
        {
            job.State = JobState.Assigned;
            job.ExecutorId = executor.Id;
            job.Attempt++;
            job.LastActivity = now;
            await store.UpdateAsync(job, ct);
            response.Jobs.Add(new JobAssignment { JobId = job.Id, Attempt = job.Attempt, Name = job.Name, CreatedAt = job.CreatedAt, Job = job.Submission });
        }

        return response;
    }

    private async Task FinishLockedAsync(JobRecord record, JobState state, string? error, CancellationToken ct)
    {
        record.State = state;
        record.Error = error;
        record.FinishedAt = time.GetUtcNow();
        record.LastActivity = record.FinishedAt.Value;
        await store.UpdateAsync(record, ct);
    }

    private async Task HandleLostLockedAsync(JobRecord job, string reason, CancellationToken ct)
    {
        logger.LogWarning("Job {Id} lost: {Reason}", job.Id, reason);
        AppendLogs(job, [$"[controller] {reason}"]);
        if (job.CancelRequested)
        {
            await FinishLockedAsync(job, JobState.Cancelled, reason, ct);
        }
        else if (job.Attempt < job.Submission.MaxAttempts)
        {
            job.State = JobState.Queued;
            job.ExecutorId = null;
            job.StartedAt = null;
            job.LastActivity = time.GetUtcNow();
            await store.UpdateAsync(job, ct);
        }
        else
        {
            await FinishLockedAsync(job, JobState.Failed, reason, ct);
        }
    }

    private void AppendLogs(JobRecord record, List<string> lines)
    {
        foreach (var line in lines)
        {
            if (record.Logs.Count >= _options.MaxLogLinesPerJob)
            {
                if (!record.LogsTruncated)
                {
                    record.LogsTruncated = true;
                    record.Logs.Add("[controller] log limit reached; further output dropped.");
                }

                return;
            }

            record.Logs.Add(line);
        }
    }

    private async Task<Dictionary<Guid, List<Guid>>> ActiveByExecutorAsync(CancellationToken ct)
    {
        var result = new Dictionary<Guid, List<Guid>>();
        foreach (var state in new[] { JobState.Assigned, JobState.Running })
        {
            foreach (var job in await store.ListAsync(state, ct: ct))
            {
                if (job.ExecutorId is { } id)
                {
                    if (!result.TryGetValue(id, out var list))
                    {
                        result[id] = list = [];
                    }

                    list.Add(job.Id);
                }
            }
        }

        return result;
    }

    private static ExecutorInfo ToInfo(ExecutorRecord e, Dictionary<Guid, List<Guid>> active)
    {
        var jobs = active.GetValueOrDefault(e.Id) ?? [];
        return new ExecutorInfo
        {
            Id = e.Id,
            Name = e.Name,
            State = e.State,
            Accepting = e.Accepting && e.State == ExecutorState.Online,
            Capacity = e.Capacity,
            RunningJobs = jobs.Count,
            Tags = [.. e.Tags],
            Version = e.Version,
            RegisteredAt = e.RegisteredAt,
            LastSeen = e.LastSeen,
            JobIds = [.. jobs],
        };
    }

    private string? ExecutorName(Guid? id) => id is { } g && _executors.TryGetValue(g, out var e) ? e.Name : null;

    private static bool Matches(ExecutorRecord executor, JobRecord job) =>
        job.Submission.Tags.All(t => executor.Tags.Contains(t, StringComparer.OrdinalIgnoreCase));

    private static bool FixedEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    private static string DefaultName(JobSubmission s) => s.Kind == JobKind.Ai
        ? "ai: " + (s.Ai?.AllPrompts().ToList() is { Count: > 1 } many ? $"{many.Count} prompts" : Truncate(s.Ai?.AllPrompts().FirstOrDefault()?.Prompt ?? "", 40))
        : "task: " + (s.Task?.Path is { Length: > 0 } p && p != "." ? p : s.Repository.Url);

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    private static void Validate(JobSubmission s)
    {
        ArgumentNullException.ThrowIfNull(s);
        if (string.IsNullOrWhiteSpace(s.Repository?.Url))
        {
            throw new ArgumentException("Repository.Url is required.", nameof(s));
        }

        if (s.Kind == JobKind.Ai)
        {
            var prompts = s.Ai?.AllPrompts().ToList() ?? [];
            if (prompts.Count == 0 || prompts.Any(p => string.IsNullOrWhiteSpace(p.Prompt)))
            {
                throw new ArgumentException("AI jobs need at least one prompt (Ai.Prompt or Ai.Prompts), and none may be empty.", nameof(s));
            }

            if (s.Ai!.MaxAttempts is < 1 || s.Ai.PromptTimeoutSeconds is < 1 || s.Ai.MaxParallelPrompts is < 1)
            {
                throw new ArgumentException("Ai.MaxAttempts, PromptTimeoutSeconds and MaxParallelPrompts must be positive.", nameof(s));
            }
        }

        if (s.MaxAttempts < 1)
        {
            throw new ArgumentException("MaxAttempts must be at least 1.", nameof(s));
        }

        if (s.TimeoutSeconds is <= 0)
        {
            throw new ArgumentException("TimeoutSeconds must be positive.", nameof(s));
        }
    }

    /// <summary>A reusable "something changed" broadcast used to wake long-polling executors.</summary>
    private sealed class Signal
    {
        private TaskCompletionSource _current = New();

        public Task Current => _current.Task;

        public void Pulse() => Interlocked.Exchange(ref _current, New()).TrySetResult();

        public static async Task WaitAsync(Task waiter, TimeSpan timeout, CancellationToken ct)
        {
            try
            {
                await waiter.WaitAsync(timeout, ct);
            }
            catch (TimeoutException)
            {
                // The wait ran out without a pulse: that is the normal end of a long poll, not an error.
            }
        }

        private static TaskCompletionSource New() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
