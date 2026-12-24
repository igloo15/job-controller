using System.Net;
using System.Net.Http.Headers;
using JobController.Contracts;
using JobController.Contracts.Protocol;
using JobExecutor.Configuration;
using Microsoft.Extensions.Options;

namespace JobExecutor.Client;

/// <summary>Speaks the executor protocol to the controller.</summary>
public sealed class ControllerClient(HttpClient http, IOptions<ExecutorOptions> options, ILogger<ControllerClient> logger)
{
    private readonly ExecutorOptions _options = options.Value;
    private volatile string? _token;

    public Guid? ExecutorId { get; private set; }
    public bool IsRegistered => _token is not null;

    public async Task RegisterAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        var request = new RegisterRequest
        {
            RegistrationToken = _options.RegistrationToken,
            Name = _options.Name,
            Capacity = _options.MaxParallelTasks,
            Tags = [.. _options.Tags],
            Version = typeof(ControllerClient).Assembly.GetName().Version?.ToString(),
        };
        using var response = await http.PostAsJsonAsync("register", request, JobJson.Options, cts.Token);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            logger.LogError("The controller rejected the registration token (HTTP {Status}).", (int)response.StatusCode);
            throw new InvalidOperationException("The controller rejected the registration token.");
        }

        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<RegisterResponse>(JobJson.Options, cts.Token)
                   ?? throw new InvalidOperationException("Empty registration response.");
        ExecutorId = body.ExecutorId;
        _token = body.Token;
        logger.LogDebug("Registered as {ExecutorId} with {Url}.", body.ExecutorId, http.BaseAddress);
    }

    public async Task<PollResponse> PollAsync(PollRequest request, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(request.WaitSeconds + 30));
        using var message = Authorized(HttpMethod.Post, "poll", request);
        using var response = await http.SendAsync(message, cts.Token);
        ThrowIfUnauthorized(response);
        response.EnsureSuccessStatusCode();
        var poll = await response.Content.ReadFromJsonAsync<PollResponse>(JobJson.Options, cts.Token) ?? new PollResponse();
        logger.LogTrace("Poll answered with {Jobs} job(s) and {Cancels} cancellation(s).", poll.Jobs.Count, poll.CancelJobIds.Count);
        return poll;
    }

    /// <summary>Sends a job update. Returns false if the controller no longer wants it (job unknown or owned by someone else).</summary>
    public async Task<bool> UpdateAsync(Guid jobId, JobUpdate update, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(30));
        using var message = Authorized(HttpMethod.Post, $"jobs/{jobId}/update", update);
        using var response = await http.SendAsync(message, cts.Token);
        ThrowIfUnauthorized(response);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            logger.LogDebug("The controller rejected an update for job {JobId} (HTTP {Status}).", jobId, (int)response.StatusCode);
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    public void ForgetRegistration()
    {
        logger.LogDebug("Dropping the executor token.");
        _token = null;
    }

    private HttpRequestMessage Authorized<T>(HttpMethod method, string path, T body)
    {
        var token = _token ?? throw new UnauthorizedException();
        return new HttpRequestMessage(method, path)
        {
            Content = JsonContent.Create(body, options: JobJson.Options),
            Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) },
        };
    }

    private void ThrowIfUnauthorized(HttpResponseMessage response)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            logger.LogDebug("The controller answered 401 Unauthorized.");
            throw new UnauthorizedException();
        }
    }
}
