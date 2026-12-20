using JobController.Abstractions;
using JobController.Definitions;
using JobController.Execution;
using JobController.Git;
using JobController.Options;
using JobController.Runs;
using JobController.Scheduling;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace JobController;

public static class ServiceCollectionExtensions
{
    /// <summary>Adds the job controller, configured in code.</summary>
    /// <example><code>builder.Services.AddJobController(o => { o.Repository.Url = "https://..."; });</code></example>
    public static IServiceCollection AddJobController(this IServiceCollection services, Action<JobControllerOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        services.AddOptions<JobControllerOptions>().Configure(configure);
        return services.AddCore();
    }

    /// <summary>Adds the job controller, bound from the <c>JobController</c> configuration section.</summary>
    public static IServiceCollection AddJobController(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<JobControllerOptions>().Bind(configuration.GetSection(JobControllerOptions.SectionName));
        return services.AddCore();
    }

    private static IServiceCollection AddCore(this IServiceCollection services)
    {
        services.AddOptions<JobControllerOptions>()
            .Validate(o => !string.IsNullOrWhiteSpace(o.Repository.Url), "JobController:Repository:Url is required.")
            .Validate(o => o.MaxConcurrentRuns > 0, "JobController:MaxConcurrentRuns must be positive.")
            .ValidateOnStart();

        // TryAdd so host applications can pre-register replacements.
        services.TryAddSingleton<ITaskRepositorySource, LibGit2RepositorySource>();
        services.TryAddSingleton<ITaskDefinitionLoader, YamlTaskDefinitionLoader>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<InMemoryRunStore>();
        services.TryAddSingleton<TaskRegistry>();
        services.TryAddSingleton<QuartzTaskScheduler>();
        services.TryAddSingleton<TaskRunner>();
        services.TryAddSingleton<RepositorySyncService>();
        services.TryAddSingleton<IJobController, DefaultJobController>();

        // Executors are additive: later registrations win per language.
        services.AddSingleton<IScriptExecutor, CSharpScriptExecutor>();
        services.AddSingleton<IScriptExecutor, JavaScriptScriptExecutor>();
        services.AddSingleton<IScriptExecutor, LuaScriptExecutor>();
        services.AddSingleton<IScriptExecutor, PythonProcessExecutor>();
        services.AddSingleton<IScriptExecutor, NodeProcessExecutor>();

        // Hosted services: the runner drains in-flight runs on shutdown; the sync service keeps tasks up to date.
        // Quartz itself is NOT registered here: the host application owns it (see docs/host-api.md).
        services.AddSingleton<IHostedService>(sp => sp.GetRequiredService<TaskRunner>());
        services.AddHostedService<SyncHostedService>();
        return services;
    }
}
