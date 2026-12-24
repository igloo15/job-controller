namespace JobController.Contracts.Jobs;

public sealed class JobLogPage
{
    /// <summary>Pass this as <c>offset</c> to fetch the next page.</summary>
    public int NextOffset { get; init; }
    public List<string> Lines { get; init; } = [];
}

// ---- executor protocol ----
