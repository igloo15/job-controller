namespace JobController.Contracts.Protocol;

/// <summary>What an executor tells the controller on every poll.</summary>
public sealed class PollRequest
{
    /// <summary>False while draining or shutting down: the executor will not take new jobs.</summary>
    public bool Accepting { get; init; } = true;
    public int Capacity { get; init; } = 1;
    public List<RunningJobStatus> Running { get; init; } = [];
    public List<string> Tags { get; init; } = [];

    /// <summary>How long the controller may hold the request open waiting for work (long poll).</summary>
    public int WaitSeconds { get; init; }
}
