namespace JobController.Contracts.Protocol;

public sealed class RegisterRequest
{
    public required string RegistrationToken { get; init; }
    public required string Name { get; init; }
    public int Capacity { get; init; } = 1;
    public List<string> Tags { get; init; } = [];
    public string? Version { get; init; }
}
