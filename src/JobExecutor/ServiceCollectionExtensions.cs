using JobExecutor.Client;
using JobExecutor.Configuration;
using JobExecutor.Execution;
using JobExecutor.Handlers;
using JobExecutor.Handlers.Ai;
using JobExecutor.Handlers.Tasks;
using JobExecutor.Hosting;
using Microsoft.Extensions.Options;

namespace JobExecutor;

public static class ServiceCollectionExtensions
{
    /// <summary>Adds the executor: controller client, job runner, handlers and the polling loop.</summary>
    public static IServiceCollection AddJobExecutor(this IServiceCollection services, Action<ExecutorOptions>? configure = null)
    {
        var builder = services.AddOptions<ExecutorOptions>();
        if (configure is not null)
        {
            builder.Configure(configure);
        }

        services.AddSingleton<IValidateOptions<ExecutorOptions>, ExecutorOptionsValidator>();
        builder.ValidateOnStart(); // fail at startup, with a readable message, instead of retrying a bad configuration forever

        // One client for the whole process: it holds the executor's registration token.
        services.AddSingleton(sp =>
        {
            var url = sp.GetRequiredService<IOptions<ExecutorOptions>>().Value.ControllerUrl;
            var http = new HttpClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(2) })
            {
                Timeout = Timeout.InfiniteTimeSpan, // per-request timeouts are applied by the client
            };
            if (!string.IsNullOrWhiteSpace(url))
            {
                http.BaseAddress = new Uri(url.TrimEnd('/') + "/");
            }

            return new ControllerClient(http, sp.GetRequiredService<IOptions<ExecutorOptions>>(), sp.GetRequiredService<ILogger<ControllerClient>>());
        });
        services.AddSingleton<IJobHandler, TaskJobHandler>();
        services.AddSingleton<IJobHandler, AiJobHandler>();
        services.AddSingleton<JobRunner>();
        services.AddSingleton<PollingService>();
        services.AddHostedService(sp => sp.GetRequiredService<PollingService>());
        services.AddOptions<HostOptions>().Configure<IOptions<ExecutorOptions>>((host, executor) =>
            host.ShutdownTimeout = TimeSpan.FromSeconds(executor.Value.ShutdownGraceSeconds + 15));
        return services;
    }
}
