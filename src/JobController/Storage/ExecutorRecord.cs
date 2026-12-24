using JobController.Contracts.Executors;

namespace JobController.Storage;

internal sealed class ExecutorRecord
{
    public Guid Id { get; init; }
    public string Token { get; init; } = "";
    public string Name { get; set; } = "";
    public int Capacity { get; set; } = 1;
    public List<string> Tags { get; set; } = [];
    public bool Accepting { get; set; } = true;
    public string? Version { get; set; }
    public ExecutorState State { get; set; } = ExecutorState.Online;
    public DateTimeOffset RegisteredAt { get; init; }
    public DateTimeOffset LastSeen { get; set; }
}
