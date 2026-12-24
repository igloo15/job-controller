using System.Text.Json;
using JobExecutor.Execution;

namespace JobExecutor.Handlers.Ai;

/// <summary>Reads the newline-delimited JSON events printed by <c>opencode run --format json</c>.</summary>
internal sealed class OpenCodeEvents(JobContext ctx, string prefix = "")
{
    /// <summary>The last text part the model produced: its answer.</summary>
    public string FinalText { get; private set; } = "";

    public string? Error { get; private set; }

    public void Handle(string line)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            ctx.Log(line); // not an event (e.g. a startup message): keep it in the job log
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                ctx.Log(line);
                return;
            }

            var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            root.TryGetProperty("part", out var part);
            switch (type)
            {
                case "text" when part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var text):
                    FinalText = text.GetString() ?? "";
                    ctx.Log(prefix + "[assistant] " + FinalText);
                    break;
                case "tool_use" when part.ValueKind == JsonValueKind.Object && part.TryGetProperty("tool", out var tool):
                    ctx.Log(prefix + "[tool] " + tool.GetString());
                    break;
                case "error":
                    Error = root.TryGetProperty("error", out var err) ? err.ToString() : line;
                    ctx.Log(prefix + "[error] " + Error);
                    break;
                default:
                    ctx.Logger.LogTrace("Job {JobId}: ignored OpenCode event '{Type}'.", ctx.JobId, type);
                    break;
            }
        }
    }
}
