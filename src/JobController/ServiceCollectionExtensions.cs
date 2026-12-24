using JobController.Abstractions;
using JobController.Balancing;
using JobController.Services;
using JobController.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JobController;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Adds the job control plane. Register your own <see cref="IJobStore"/> or <see cref="ILoadBalancer"/> beforehand to replace the defaults.
    /// </summary>
    public static IServiceCollection AddJobController(this IServiceCollection services, Action<JobControllerOptions>? configure = null)
    {
        var builder = services.AddOptions<JobControllerOptions>();
        if (configure is not null)
        {
            builder.Configure(configure);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IJobStore, InMemoryJobStore>();
        services.TryAddSingleton<ILoadBalancer, LeastLoadedLoadBalancer>();
        services.TryAddSingleton<JobControllerService>();
        services.TryAddSingleton<IJobController>(sp => sp.GetRequiredService<JobControllerService>());
        services.AddHostedService<ExecutorMonitorService>();
        return services;
    }
}
