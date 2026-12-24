using JobController;

// A minimal host for the control plane. Executors poll /executor-api; the web UI (wwwroot) and /api manage jobs.
var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddKeyPerFile(builder.Configuration["SecretsPath"] ?? "/run/secrets", optional: true); // e.g. JobController__RegistrationToken
builder.Services.AddJobController(o =>
{
    o.RegistrationToken = builder.Configuration["JobController:RegistrationToken"] ?? "dev-registration-token";
});

var app = builder.Build();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapJobControllerExecutorEndpoints("/executor-api");
app.MapJobControllerApi("/api"); // add .RequireAuthorization() once the host has authentication

// Settings the web UI needs: where the sample tasks (samples/tasks) are served from.
string[] sampleTasks = ["hello", "python", "node", "lua", "dotnet", "slow", "fail"];
app.MapGet("/demo/config", () => new
{
    taskRepoUrl = builder.Configuration["Sample:TaskRepoUrl"] ?? "git://sample-git/tasks.git",
    tasks = sampleTasks,
});

app.Run();
