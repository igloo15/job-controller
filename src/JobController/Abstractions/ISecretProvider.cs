namespace JobController.Abstractions;

/// <summary>
/// Resolves the secrets a task lists under <c>secrets:</c> in its <c>task.yaml</c>. The default implementation reads the
/// <c>JobController:Secrets</c> section of the host's configuration (so environment variables such as
/// <c>JobController__Secrets__API_KEY</c>, user-secrets and mounted secret files all work) and deliberately exposes nothing else
/// from the configuration to tasks. Register your own implementation to read from a vault.
/// </summary>
public interface ISecretProvider
{
    /// <summary>The secret's value, or <c>null</c> when it is not configured.</summary>
    string? GetSecret(string name);
}
