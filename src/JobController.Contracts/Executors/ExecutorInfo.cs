namespace JobController.Contracts.Executors;

/// <summary>Controller's view of an executor.</summary>
public sealed class ExecutorInfo
{
    public Guid Id { get; init; }
    public string Name { get; init; } = "";
    public ExecutorState State { get; init; }
    public bool Accepting { get; init; }
    public int Capacity { get; init; }
    public int RunningJobs { get; init; }
    public List<string> Tags { get; init; } = [];
    public string? Version { get; init; }
    public DateTimeOffset RegisteredAt { get; init; }
    public DateTimeOffset LastSeen { get; init; }
    public List<Guid> JobIds { get; init; } = [];
}
