using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobController.ScriptHost;
using JobController.Scripting;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

// Protocol (shared with the Python and TypeScript shims):
//   stdin  : one JSON document { taskId, runId, attempt, trigger, parameters, secrets, script }
//   stderr : log lines "LEVEL: message"   (Console.WriteLine from the script is routed here too)
//   stdout : final line {"output": <value>}
//   exit   : 0 on success, 1 on failure
var realOut = Console.Out;
Console.SetOut(Console.Error);

try
{
    using var doc = JsonDocument.Parse(await Console.In.ReadToEndAsync());
    var root = doc.RootElement;
    var scriptPath = root.GetProperty("script").GetString()!;

    var ctx = new ScriptContext(
        root.GetProperty("taskId").GetString()!,
        Guid.Parse(root.GetProperty("runId").GetString()!),
        root.GetProperty("attempt").GetInt32(),
        root.GetProperty("trigger").GetString()!,
        ToDictionary(root.GetProperty("parameters")),
        root.TryGetProperty("secrets", out var secrets) ? ToDictionary(secrets).ToDictionary(kv => kv.Key, kv => kv.Value?.ToString() ?? "") : [],
        new ScriptLog(),
        CancellationToken.None);

    var options = ScriptOptions.Default
        .AddReferences(typeof(Enumerable).Assembly, typeof(JsonSerializer).Assembly, typeof(HttpClient).Assembly, typeof(Regex).Assembly, typeof(ScriptContext).Assembly)
        .AddImports(
            "System", "System.IO", "System.Linq", "System.Collections.Generic", "System.Text", "System.Text.Json",
            "System.Text.RegularExpressions", "System.Net.Http", "System.Threading", "System.Threading.Tasks", "JobController.Scripting")
        .WithFilePath(scriptPath)
        .WithSourceResolver(new SourceFileResolver([], Path.GetDirectoryName(scriptPath)));

    var script = CSharpScript.Create<object?>(await File.ReadAllTextAsync(scriptPath), options, typeof(ScriptHostGlobals));
    var errors = script.Compile().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
    if (errors.Length > 0)
    {
        Console.Error.WriteLine("ERROR: Compilation failed:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
        return 1;
    }

    var state = await script.RunAsync(new ScriptHostGlobals { ctx = ctx });
    await realOut.WriteAsync("\n" + JsonSerializer.Serialize(new { output = state.ReturnValue }) + "\n");
    await realOut.FlushAsync();
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("ERROR: " + ex);
    return 1;
}

static Dictionary<string, object?> ToDictionary(JsonElement element)
    => element.ValueKind == JsonValueKind.Object
        ? element.EnumerateObject().ToDictionary(p => p.Name, p => Convert(p.Value))
        : [];

// The same shapes the in-process executor hands scripts: long/double numbers, dictionaries and List<object?>.
static object? Convert(JsonElement e) => e.ValueKind switch
{
    JsonValueKind.Object => ToDictionary(e),
    JsonValueKind.Array => e.EnumerateArray().Select(Convert).ToList(),
    JsonValueKind.String => e.GetString(),
    JsonValueKind.Number => e.TryGetInt64(out var l) ? l : e.GetDouble(),
    JsonValueKind.True => true,
    JsonValueKind.False => false,
    _ => null,
};
