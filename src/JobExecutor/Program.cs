using JobExecutor;
using JobExecutor.Client;
using JobExecutor.Configuration;
using JobExecutor.Execution;
using JobExecutor.Hosting;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

// Configuration, lowest to highest precedence (the first four are added by WebApplication.CreateBuilder):
//   appsettings.json -> appsettings.{Environment}.json -> environment variables (Executor__ControllerUrl, ...) -> command line
//   -> secret files. Docker/Kubernetes secrets are one file per setting, named like the setting with "__" for ":"
//   (e.g. /run/secrets/Executor__RegistrationToken), and are added last so they win over everything else.
builder.Configuration.AddKeyPerFile(builder.Configuration["SecretsPath"] ?? "/run/secrets", optional: true);
builder.Services.Configure<ExecutorOptions>(builder.Configuration.GetSection("Executor"));
builder.Services.AddJobExecutor();

var app = builder.Build();

app.MapGet("/healthz", () => Results.Ok("ok"));
app.MapGet("/status", (IOptions<ExecutorOptions> options, ControllerClient client, JobRunner runner, PollingService poller) => Results.Ok(new
{
    name = options.Value.Name,
    registered = client.IsRegistered,
    executorId = client.ExecutorId,
    capacity = options.Value.MaxParallelTasks,
    activeJobs = runner.ActiveCount,
    runningJobIds = runner.Snapshot().Select(j => j.JobId),
    lastPollAt = poller.LastPollAt,
}));

app.Run();
