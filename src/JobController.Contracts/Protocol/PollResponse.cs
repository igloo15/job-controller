namespace JobController.Contracts.Protocol;

public sealed class PollResponse
{
    /// <summary>Empty means "OK, nothing for you right now".</summary>
    public List<JobAssignment> Jobs { get; init; } = [];

    /// <summary>Jobs the executor should stop.</summary>
    public List<Guid> CancelJobIds { get; init; } = [];
}
