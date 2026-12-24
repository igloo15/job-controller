using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace JobExecutor.Handlers.Tasks;

/// <summary>The <c>task.yaml</c> found in a task folder.</summary>
public sealed class TaskDefinition
{
    public string? Name { get; set; }

    /// <summary><c>python</c>, <c>node</c>, <c>dotnet</c>, <c>bash</c>, <c>lua</c> or <c>command</c>.</summary>
    public string Runtime { get; set; } = "";

    /// <summary>Script file relative to the task folder (or, for <c>command</c>, the shell command line).</summary>
    public string Entry { get; set; } = "";

    public List<string> Args { get; set; } = [];
    public Dictionary<string, string> Env { get; set; } = [];

    /// <summary>Shell commands run (in order) before the entry, for example <c>pip install -r requirements.txt</c>.</summary>
    public List<string> Setup { get; set; } = [];

    public int? TimeoutSeconds { get; set; }

    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    public static TaskDefinition Parse(string yaml)
    {
        var def = Deserializer.Deserialize<TaskDefinition?>(yaml) ?? throw new InvalidOperationException("task.yaml is empty.");
        if (string.IsNullOrWhiteSpace(def.Entry))
        {
            throw new InvalidOperationException("task.yaml: 'entry' is required.");
        }

        if (!Runtimes.Contains(def.Runtime.ToLowerInvariant()))
        {
            throw new InvalidOperationException($"task.yaml: 'runtime' must be one of {string.Join(", ", Runtimes)} (was '{def.Runtime}').");
        }

        def.Runtime = def.Runtime.ToLowerInvariant();
        return def;
    }

    private static readonly string[] Runtimes = ["python", "node", "dotnet", "bash", "lua", "command"];

    /// <summary>The executable and arguments that run the entry.</summary>
    public (string FileName, List<string> Args) BuildCommand() => Runtime switch
    {
        "python" => ("python3", [Entry, .. Args]),
        "node" => ("node", [Entry, .. Args]),
        "dotnet" => ("dotnet", ["run", Entry, "--", .. Args]),
        "bash" => ("bash", [Entry, .. Args]),
        "lua" => ("lua", [Entry, .. Args]),
        _ => ("bash", ["-c", Entry, "task", .. Args]),
    };
}
