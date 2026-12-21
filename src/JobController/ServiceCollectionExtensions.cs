using JobController.Abstractions;
using JobController.Definitions;
using JobController.Execution;
using JobController.Git;
using JobController.History;
using JobController.Options;
using JobController.Runs;
using JobController.Scheduling;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace JobController;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Stores run history, run logs and pause state in the host's own EF Core database instead of the library's SQLite file.
    /// The host must (1) call <c>modelBuilder.ApplyJobControllerModel()</c> in <c>OnModelCreating</c>, (2) add and apply a migration, and
    /// (3) register the context with <c>AddDbContextFactory&lt;TDbContext&gt;</c> (or <c>AddPooledDbContextFactory</c>). The library never
    /// creates or alters tables in the host's database, and it uses short-lived contexts from the factory, never the host's scoped one.
    /// Call before or after <see cref="AddJobController(IServiceCollection, Action{JobControllerOptions})"/>.
    /// </summary>
    /// <typeparam name="TDbContext">The host's context that contains the JobController model.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection, for chaining.</returns>
    public static IServiceCollection AddJobControllerHistory<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IRunHistoryStore, HostDatabaseRunHistoryStore<TDbContext>>());
        return services;
    }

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
            .Validate(o => o.History.MaxLogLinesPerRun >= 0 && o.History.MaxRunsPerTask >= 0, "JobController:History limits must not be negative.")
            .ValidateOnStart();

        // TryAdd so host applications can pre-register replacements.
        services.TryAddSingleton<ITaskRepositorySource, LibGit2RepositorySource>();
        services.TryAddSingleton<ITaskDefinitionLoader, YamlTaskDefinitionLoader>();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<InMemoryRunStore>();
        services.TryAddSingleton<TaskSnapshotStore>();
        services.TryAddSingleton<TaskControlState>();
        services.TryAddSingleton<ISecretProvider, ConfigurationSecretProvider>();
        services.TryAddSingleton<IRunHistoryStore>(sp => sp.GetRequiredService<IOptions<JobControllerOptions>>().Value.History.Mode == HistoryMode.Memory
            ? new InMemoryRunHistoryStore()
            : ActivatorUtilities.CreateInstance<SqliteRunHistoryStore>(sp));
        services.TryAddSingleton<TaskRegistry>();
        services.TryAddSingleton<QuartzTaskScheduler>();
        services.TryAddSingleton<TaskRunner>();
        services.TryAddSingleton<RepositorySyncService>();
        services.TryAddSingleton<IJobController, DefaultJobController>();

        // Executors are additive: later registrations win per language.
        services.AddSingleton<CSharpInProcessExecutor>();
        services.AddSingleton<CSharpProcessExecutor>();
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
