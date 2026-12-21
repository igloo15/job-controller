using JobController.Abstractions;
using JobController.Options;
using Microsoft.Extensions.Configuration;

namespace JobController.Execution;

/// <summary>Reads secrets from the <c>JobController:Secrets</c> configuration section only, so tasks cannot reach the rest of the host's configuration.</summary>
internal sealed class ConfigurationSecretProvider(IServiceProvider services) : ISecretProvider
{
    public string? GetSecret(string name)
        => services.GetService(typeof(IConfiguration)) is IConfiguration config
            ? config.GetSection($"{JobControllerOptions.SectionName}:Secrets")[name]
            : null;
}
