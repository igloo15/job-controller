using System.Text.Json;

// The executor writes the job context as JSON; the same values are also JOB_* environment variables.
var ctx = JsonDocument.Parse(File.ReadAllText(Environment.GetEnvironmentVariable("JOB_CONTEXT_FILE")!)).RootElement;
Console.WriteLine($"{ctx.GetProperty("task_name").GetString()} on {ctx.GetProperty("executor_name").GetString()}");
Console.WriteLine($"started {ctx.GetProperty("started_at").GetString()}; triggered by '{ctx.GetProperty("trigger").GetString()}'");
Console.WriteLine($".NET {Environment.Version}");
