using JobController.Models;
using JobController.Validation;

// jobcontroller validate [path] [--tasks-path tasks] [--format text|json|github]
// jobcontroller list     [path] [--tasks-path tasks]
// Exit codes: 0 ok, 1 the repository has invalid tasks, 2 usage or I/O error.
return await Cli.RunAsync(args);

internal static class Cli
{
    private static readonly System.Text.Json.JsonSerializerOptions Indented = new() { WriteIndented = true };

    private const string Usage = """
        JobController task repository tool

        Usage:
          jobcontroller validate [path] [--tasks-path <folder>] [--format text|json|github]
          jobcontroller list     [path] [--tasks-path <folder>]

        path          root of the tasks repository (default: current directory)
        --tasks-path  folder holding the task folders (default: tasks)
        --format      text (default), json, or github (workflow annotations)

        Exit codes: 0 valid, 1 invalid tasks found, 2 usage or I/O error.
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        var command = args[0];
        string path = ".", tasksPath = "tasks", format = "text";
        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--tasks-path" when i + 1 < args.Length:
                    tasksPath = args[++i];
                    break;
                case "--format" when i + 1 < args.Length:
                    format = args[++i];
                    break;
                case var a when !a.StartsWith('-'):
                    path = a;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown or incomplete option '{args[i]}'.\n\n{Usage}");
                    return 2;
            }
        }

        if (command is not ("validate" or "list") || format is not ("text" or "json" or "github"))
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        if (!Directory.Exists(path))
        {
            Console.Error.WriteLine($"Directory not found: {path}");
            return 2;
        }

        var report = await TaskRepositoryValidator.ValidateAsync(path, tasksPath);
        return command == "list" ? List(report) : Validate(report, tasksPath, format);
    }

    private static int List(ValidationReport report)
    {
        foreach (var t in report.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
        {
            var schedule = t.Schedule.Cron is { } cron ? $"cron {cron} ({t.Schedule.TimeZone})" : $"every {t.Schedule.Interval}";
            Console.WriteLine($"{t.Id,-24} {t.Script.Language,-11} {(t.Enabled ? "enabled " : "disabled")} {schedule}");
        }

        foreach (var (folder, errors) in report.Errors)
        {
            Console.WriteLine($"{folder,-24} INVALID     {errors.Count} problem(s)");
        }

        return report.IsValid ? 0 : 1;
    }

    private static int Validate(ValidationReport report, string tasksPath, string format)
    {
        switch (format)
        {
            case "json":
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(
                    new
                    {
                        valid = report.IsValid,
                        tasks = report.Tasks.Select(t => t.Id),
                        errors = report.Errors,
                    },
                    Indented));
                break;

            case "github":
                // Workflow commands: each problem becomes an annotation on the task's task.yaml.
                foreach (var (folder, errors) in report.Errors)
                {
                    var file = folder == "(repository)" ? tasksPath : $"{tasksPath.Trim('/')}/{folder}/task.yaml";
                    foreach (var error in errors)
                    {
                        var message = error.Replace("%", "%25").Replace("\r", "%0D").Replace("\n", "%0A");
                        Console.WriteLine($"::error file={file},title=Invalid task '{folder}'::{message}");
                    }
                }

                break;

            default:
                foreach (var t in report.Tasks.OrderBy(t => t.Id, StringComparer.Ordinal))
                {
                    Console.WriteLine($"  ok       {t.Id} ({t.Script.Language})");
                }

                foreach (var (folder, errors) in report.Errors)
                {
                    Console.WriteLine($"  INVALID  {folder}");
                    foreach (var error in errors)
                    {
                        Console.WriteLine($"             - {error}");
                    }
                }

                Console.WriteLine(report.IsValid
                    ? $"\n{report.Tasks.Count} task(s) valid."
                    : $"\n{report.Errors.Count} invalid, {report.Tasks.Count} valid.");
                break;
        }

        return report.IsValid ? 0 : 1;
    }
}
