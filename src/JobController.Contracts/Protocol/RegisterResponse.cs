namespace JobController.Contracts.Protocol;

public sealed class RegisterResponse
{
    public Guid ExecutorId { get; init; }

    /// <summary>Bearer token for all further calls.</summary>
    public string Token { get; init; } = "";
}
