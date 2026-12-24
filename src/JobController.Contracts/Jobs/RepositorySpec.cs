namespace JobController.Contracts.Jobs;

/// <summary>A git repository an executor clones to run a job.</summary>
public sealed class RepositorySpec
{
    public required string Url { get; init; }

    /// <summary>Branch, tag or commit SHA. Defaults to the remote's default branch.</summary>
    public string? Ref { get; init; }

    /// <summary>Optional HTTP basic-auth user name (for example <c>x-access-token</c>). Defaults to <c>git</c> when only a token is set.</summary>
    public string? Username { get; init; }

    /// <summary>Optional HTTP basic-auth password or access token. Treated as a secret and redacted from logs.</summary>
    public string? Token { get; init; }
}
