using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml;
using Json.Schema;
using JobController.Abstractions;
using JobController.Models;
using JobController.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Quartz;
using RetryPolicy = JobController.Models.RetryPolicy;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace JobController.Definitions;

/// <summary>
/// Reads <c>&lt;TasksPath&gt;/*/task.yaml</c>, validates each against the embedded JSON Schema plus semantic rules
/// (see docs/task-schema.md), and maps it to a <see cref="TaskDefinition"/>. One bad task never blocks the others.
/// </summary>
internal sealed partial class YamlTaskDefinitionLoader : ITaskDefinitionLoader
{
    internal const string TaskFileName = "task.yaml";
    internal const string RepositoryErrorKey = "(repository)";

    private static readonly Lazy<JsonSchema> Schema = new(LoadSchema);

    private static readonly Dictionary<string, (ScriptLanguage Language, string[] Extensions)> Languages = new(StringComparer.Ordinal)
    {
        ["csharp"] = (ScriptLanguage.CSharp, [".csx"]),
        ["python"] = (ScriptLanguage.Python, [".py"]),
        ["lua"] = (ScriptLanguage.Lua, [".lua"]),
        ["javascript"] = (ScriptLanguage.JavaScript, [".js", ".mjs"]),
        ["typescript"] = (ScriptLanguage.TypeScript, [".ts"]),
    };

    private readonly JobControllerOptions _options;
    private readonly ILogger<YamlTaskDefinitionLoader> _logger;

    public YamlTaskDefinitionLoader(IOptions<JobControllerOptions> options, ILogger<YamlTaskDefinitionLoader> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<TaskLoadResult> LoadAsync(RepositorySnapshot snapshot, CancellationToken cancellationToken)
    {
        var tasks = new List<TaskDefinition>();
        var errors = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

        var root = Path.GetFullPath(Path.Combine(snapshot.RootPath, _options.TasksPath));
        if (!Directory.Exists(root))
        {
            errors[RepositoryErrorKey] = [$"Tasks folder '{_options.TasksPath}' does not exist in the repository."];
            return new TaskLoadResult(tasks, errors);
        }

        var seenIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var dir in Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = Path.GetFileName(dir);
            if (folder.StartsWith('_') || folder.StartsWith('.'))
            {
                continue;
            }

            var problems = new List<string>();
            var task = await TryLoadTaskAsync(dir, folder, snapshot, problems, cancellationToken).ConfigureAwait(false);

            if (task is not null && seenIds.TryGetValue(task.Id, out var other))
            {
                problems.Add($"Duplicate task id '{task.Id}' (also used by folder '{other}').");
                task = null;
            }

            if (task is not null && problems.Count == 0)
            {
                seenIds[task.Id] = folder;
                tasks.Add(task);
            }
            else
            {
                errors[folder] = problems;
                LogInvalid(_logger, folder, string.Join("; ", problems));
            }
        }

        return new TaskLoadResult(tasks, errors);
    }

    private static async Task<TaskDefinition?> TryLoadTaskAsync(
        string dir, string folder, RepositorySnapshot snapshot, List<string> problems, CancellationToken ct)
    {
        var yamlPath = Path.Combine(dir, TaskFileName);
        if (!File.Exists(yamlPath))
        {
            problems.Add($"Missing {TaskFileName}.");
            return null;
        }

        var yamlBytes = await File.ReadAllBytesAsync(yamlPath, ct).ConfigureAwait(false);

        JsonObject json;
        try
        {
            json = ParseYaml(yamlBytes);
        }
        catch (Exception ex) when (ex is YamlException or FormatException or InvalidOperationException)
        {
            problems.Add($"{TaskFileName} is not valid YAML: {ex.Message}");
            return null;
        }

        var schemaErrors = Validate(json);
        if (schemaErrors.Count > 0)
        {
            problems.AddRange(schemaErrors);
            return null;
        }

        var id = json["id"]?.GetValue<string>() ?? folder;
        if (!IdRegex().IsMatch(id))
        {
            problems.Add($"Task id '{id}' must match ^[a-z0-9][a-z0-9_-]{{0,62}}$ (set 'id' explicitly if the folder name is not a valid id).");
        }

        var script = ReadScript(json, dir, problems);
        var schedule = ReadSchedule(json, problems);
        var execution = ReadExecution(json, problems);
        if (problems.Count > 0 || script is null || schedule is null)
        {
            return null;
        }

        var scriptBytes = await File.ReadAllBytesAsync(Path.Combine(dir, script.File), ct).ConfigureAwait(false);

        if (execution.Timeout <= TimeSpan.Zero)
        {
            problems.Add("execution.timeout must be greater than zero.");
        }

        if (execution.Retry.Delay < TimeSpan.Zero)
        {
            problems.Add("execution.retry.delay must not be negative.");
        }

        if (problems.Count > 0)
        {
            return null;
        }

        return new TaskDefinition
        {
            Id = id,
            Name = json["name"]!.GetValue<string>(),
            Description = json["description"]?.GetValue<string>(),
            Enabled = json["enabled"]?.GetValue<bool>() ?? true,
            Tags = json["tags"] is JsonArray tags ? [.. tags.Select(t => t!.GetValue<string>())] : [],
            Schedule = schedule,
            Script = script,
            Execution = execution,
            Parameters = json["parameters"] is JsonObject p ? (IReadOnlyDictionary<string, object?>)ToClr(p)! : new Dictionary<string, object?>(),
            Path = Path.GetRelativePath(snapshot.RootPath, dir).Replace('\\', '/'),
            Revision = snapshot.Revision,
            ContentHash = Hash(yamlBytes, scriptBytes),
        };
    }

    // ---- YAML / schema -------------------------------------------------------------------------------------------

    private static JsonObject ParseYaml(byte[] bytes)
    {
        var stream = new YamlStream();
        using (var reader = new StreamReader(new MemoryStream(bytes), System.Text.Encoding.UTF8))
        {
            stream.Load(reader);
        }

        if (stream.Documents.Count != 1)
        {
            throw new FormatException("Expected exactly one YAML document.");
        }

        return YamlNodeConverter.ToJson(stream.Documents[0].RootNode) as JsonObject
            ?? throw new FormatException("The document root must be a mapping.");
    }

    private static List<string> Validate(JsonObject json)
    {
        var results = Schema.Value.Evaluate(JsonSerializer.SerializeToElement(json), new EvaluationOptions { OutputFormat = OutputFormat.List });
        var errors = new List<string>();
        if (results.IsValid)
        {
            return errors;
        }

        foreach (var detail in (results.Details ?? []).Where(d => d.Errors is { Count: > 0 }))
        {
            var where = detail.InstanceLocation.ToString();
            foreach (var message in detail.Errors!.Values)
            {
                errors.Add(string.IsNullOrEmpty(where) || where == "#" ? message : $"{where}: {message}");
            }
        }

        if (errors.Count == 0)
        {
            errors.Add("task.yaml does not match the task schema.");
        }

        return errors;
    }

    private static JsonSchema LoadSchema()
    {
        using var stream = typeof(YamlTaskDefinitionLoader).Assembly.GetManifestResourceStream("task.schema.json")
            ?? throw new InvalidOperationException("Embedded task.schema.json is missing.");
        using var reader = new StreamReader(stream);
        return JsonSchema.FromText(reader.ReadToEnd());
    }

    // ---- Mapping + semantic checks -------------------------------------------------------------------------------

    private static ScriptReference? ReadScript(JsonObject json, string dir, List<string> problems)
    {
        var s = json["script"]!.AsObject();
        var (language, extensions) = Languages[s["language"]!.GetValue<string>()];
        var file = s["file"]!.GetValue<string>();

        var full = Path.GetFullPath(Path.Combine(dir, file));
        var dirPrefix = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(dirPrefix, StringComparison.Ordinal))
        {
            problems.Add($"script.file '{file}' must stay inside the task folder.");
            return null;
        }

        if (!extensions.Contains(Path.GetExtension(file), StringComparer.Ordinal))
        {
            problems.Add($"script.file '{file}' must have extension {string.Join(" or ", extensions)} for language '{s["language"]}'.");
            return null;
        }

        if (!File.Exists(full))
        {
            problems.Add($"script.file '{file}' does not exist.");
            return null;
        }

        return new ScriptReference(language, file.Replace('\\', '/'));
    }

    private static TaskSchedule? ReadSchedule(JsonObject json, List<string> problems)
    {
        var s = json["schedule"]!.AsObject();
        var cron = s["cron"]?.GetValue<string>();
        TimeSpan? interval = s["interval"] is { } i ? ParseDuration(i.GetValue<string>(), "schedule.interval", problems) : null;
        var timeZone = s["timeZone"]?.GetValue<string>() ?? "UTC";
        var startAt = ParseDate(s["startAt"], "schedule.startAt", problems);
        var endAt = ParseDate(s["endAt"], "schedule.endAt", problems);

        if (cron is not null && !IsValidCron(cron))
        {
            problems.Add($"schedule.cron '{cron}' is not a valid Quartz cron expression (6-7 fields, one day field must be '?').");
        }

        if (interval is { } span && span < TimeSpan.FromSeconds(1))
        {
            problems.Add("schedule.interval must be at least PT1S.");
        }

        try
        {
            _ = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            problems.Add($"schedule.timeZone '{timeZone}' was not found on this host.");
        }

        if (startAt is { } a && endAt is { } b && a >= b)
        {
            problems.Add("schedule.startAt must be before schedule.endAt.");
        }

        return new TaskSchedule
        {
            Cron = cron,
            Interval = interval,
            TimeZone = timeZone,
            StartAt = startAt,
            EndAt = endAt,
            RunOnStartup = s["runOnStartup"]?.GetValue<bool>() ?? false,
        };
    }

    // YAML integers load as long and decimals as double; schema "number" allows either.
    private static double AsDouble(JsonNode node) => node.AsValue().TryGetValue<long>(out var l) ? l : node.GetValue<double>();

    private static bool IsValidCron(string cron)
    {
        try
        {
            _ = new CronExpression(cron);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static ExecutionSettings ReadExecution(JsonObject json, List<string> problems)
    {
        if (json["execution"] is not JsonObject e)
        {
            return new ExecutionSettings();
        }

        var defaults = new ExecutionSettings();
        var retry = defaults.Retry;
        if (e["retry"] is JsonObject r)
        {
            retry = new RetryPolicy
            {
                MaxAttempts = r["maxAttempts"] is { } m ? checked((int)m.GetValue<long>()) : retry.MaxAttempts,
                Delay = r["delay"] is { } d ? ParseDuration(d.GetValue<string>(), "execution.retry.delay", problems) ?? retry.Delay : retry.Delay,
                BackoffFactor = r["backoffFactor"] is { } f ? AsDouble(f) : retry.BackoffFactor,
            };
        }

        return new ExecutionSettings
        {
            Timeout = e["timeout"] is { } t ? ParseDuration(t.GetValue<string>(), "execution.timeout", problems) ?? defaults.Timeout : defaults.Timeout,
            AllowOverlap = e["allowOverlap"]?.GetValue<bool>() ?? defaults.AllowOverlap,
            Retry = retry,
        };
    }

    private static TimeSpan? ParseDuration(string value, string field, List<string> problems)
    {
        try
        {
            return XmlConvert.ToTimeSpan(value);
        }
        catch (FormatException)
        {
            problems.Add($"{field} '{value}' is not a valid ISO 8601 duration.");
            return null;
        }
    }

    private static DateTimeOffset? ParseDate(JsonNode? node, string field, List<string> problems)
    {
        if (node is null)
        {
            return null;
        }

        var text = node.GetValue<string>();
        if (DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal, out var value))
        {
            return value;
        }

        problems.Add($"{field} '{text}' is not a valid date-time.");
        return null;
    }

    private static object? ToClr(JsonNode? node) => node switch
    {
        null => null,
        JsonObject o => o.ToDictionary(kv => kv.Key, kv => ToClr(kv.Value), StringComparer.Ordinal),
        JsonArray a => a.Select(ToClr).ToList(),
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => v.GetValue<string>(),
            JsonValueKind.Number => v.TryGetValue<long>(out var l) ? (object)l : v.GetValue<double>(), // cast: a bare ternary would promote long to double
            _ => null,
        },
        _ => null,
    };

    private static string Hash(byte[] yaml, byte[] script)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(yaml);
        sha.AppendData([0]);
        sha.AppendData(script);
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,62}$")]
    private static partial System.Text.RegularExpressions.Regex IdRegex();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Task folder '{Folder}' is invalid: {Problems}")]
    private static partial void LogInvalid(ILogger logger, string folder, string problems);
}
