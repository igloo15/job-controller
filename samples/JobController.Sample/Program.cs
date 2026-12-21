using System.Text.Json.Serialization;
using JobController;
using JobController.Abstractions;
using JobController.Sample;
using Quartz;

var builder = WebApplication.CreateBuilder(args);

// 1. The host application's own Quartz setup. JobController schedules onto THIS scheduler, next to your jobs.
builder.Services.AddQuartz(q =>
{
    var key = new JobKey("host-heartbeat", "host");
    q.AddJob<HostHeartbeatJob>(j => j.WithIdentity(key));
    q.AddTrigger(t => t.ForJob(key).WithIdentity("host-heartbeat-trigger", "host")
        .WithSimpleSchedule(s => s.WithInterval(TimeSpan.FromSeconds(30)).RepeatForever()));
});
builder.Services.AddQuartzHostedService(o => o.WaitForJobsToComplete = true);

// 2. JobController. Without a configured repository URL, build a local one from the bundled examples so `dotnet run` just works.
if (string.IsNullOrWhiteSpace(builder.Configuration["JobController:Repository:Url"]))
{
    var (path, branch) = SampleRepository.CreateFromExamples();
    builder.Configuration["JobController:Repository:Url"] = path;
    builder.Configuration["JobController:Repository:Branch"] = branch;
    Console.WriteLine($"No repository configured: using a local example repository at {path}");
}

builder.Services.AddJobController(builder.Configuration);

// Optional: observe runs. Any number of IRunListener registrations are called for every run, slow run and failed sync.
builder.Services.AddSingleton<IRunListener, ConsoleRunListener>();

// Optional: OpenTelemetry. The library publishes a Meter and an ActivitySource, both named "JobController"
// (see JobControllerTelemetry.Name), so any exporter can subscribe: .AddMeter("JobController") / .AddSource("JobController").

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();

// 3. Expose the library API. The library maps no endpoints itself, so routing and authorization are yours.
//    This sample is deliberately open: put authentication on these routes before using anything like it for real.
var api = app.MapGroup("/api");

api.MapGet("/tasks", (IJobController jobs) => jobs.GetTasks());

api.MapGet("/tasks/{id}", (string id, IJobController jobs)
    => jobs.GetTask(id) is { } task ? Results.Ok(task) : Results.NotFound());

api.MapGet("/status", (IJobController jobs) => jobs.GetStatuses());

api.MapGet("/status/{id}", (string id, IJobController jobs)
    => jobs.GetStatus(id) is { } status ? Results.Ok(status) : Results.NotFound());

api.MapGet("/schedule", (IJobController jobs, int? hours, int? max) =>
{
    var from = DateTimeOffset.UtcNow;
    return jobs.GetSchedule(from, from.AddHours(Math.Clamp(hours ?? 24, 1, 24 * 14)), Math.Clamp(max ?? 500, 1, 10_000));
});

api.MapGet("/running", (IJobController jobs) => jobs.GetRunningTasks());

api.MapGet("/history/{id}", (string id, IJobController jobs, int? limit) => jobs.GetHistory(id, Math.Clamp(limit ?? 20, 1, 100)));

api.MapGet("/sync", (IJobController jobs) => jobs.GetSyncStatus());

api.MapPost("/sync", async (IJobController jobs, CancellationToken ct) =>
{
    await jobs.RefreshAsync(ct);
    return Results.Ok(jobs.GetSyncStatus());
});

api.MapPost("/tasks/{id}/trigger", async (string id, IJobController jobs, CancellationToken ct) =>
{
    try
    {
        return Results.Accepted(value: new { runId = await jobs.TriggerAsync(id, ct) });
    }
    catch (KeyNotFoundException ex)
    {
        return Results.NotFound(new { error = ex.Message });
    }
    catch (InvalidOperationException ex)
    {
        return Results.Conflict(new { error = ex.Message });
    }
});

api.MapGet("/runs/{runId:guid}/logs", async (Guid runId, IJobController jobs, CancellationToken ct) => await jobs.GetRunLogsAsync(runId, ct));

api.MapPost("/tasks/{id}/pause", async (string id, IJobController jobs, CancellationToken ct) =>
{
    try
    {
        await jobs.PauseAsync(id, ct);
        return Results.Ok();
    }
    catch (KeyNotFoundException ex)
    {
        return Results.NotFound(new { error = ex.Message });
    }
});

api.MapPost("/tasks/{id}/resume", async (string id, IJobController jobs, CancellationToken ct) =>
{
    try
    {
        await jobs.ResumeAsync(id, ct);
        return Results.Ok();
    }
    catch (KeyNotFoundException ex)
    {
        return Results.NotFound(new { error = ex.Message });
    }
});

api.MapPost("/runs/{runId:guid}/cancel", (Guid runId, IJobController jobs)
    => jobs.Cancel(runId) ? Results.Ok() : Results.NotFound());

// Push-triggered sync: point your git host's push webhook at POST /hooks/git (GitHub HMAC or GitLab token).
// Only mapped when a secret is configured; the library refuses to expose it unauthenticated.
if (!string.IsNullOrEmpty(builder.Configuration["JobController:Webhook:Secret"]))
{
    app.MapJobControllerWebhook("/hooks/git");
}

// Health: healthy once a sync has succeeded and the latest one did not fail.
app.MapGet("/health", (IJobController jobs) =>
{
    var sync = jobs.GetSyncStatus();
    var healthy = sync is { LastSuccess: not null, LastError: null };
    return Results.Json(new { healthy, sync }, statusCode: healthy ? 200 : 503);
});

app.Run();
