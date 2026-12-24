using System.Text.Json;

namespace JobExecutor.Handlers.Ai;

internal static class JsonResponse
{
    /// <summary>Parses a JSON object or array, tolerating a markdown code fence or prose around it.</summary>
    public static bool TryParse(string text, out JsonElement value)
    {
        foreach (var candidate in Candidates(text))
        {
            if (TryParseDocument(candidate, out value) && value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryParseDocument(string json, out JsonElement value)
    {
        try
        {
            value = JsonElement.Parse(json);
            return true;
        }
        catch (JsonException)
        {
            // Not JSON is an expected answer here, not an error: the caller reports it and asks the model again.
            value = default;
            return false;
        }
    }

    private static IEnumerable<string> Candidates(string text)
    {
        yield return text;
        var start = text.IndexOfAny(['{', '[']);
        var end = text.LastIndexOfAny(['}', ']']);
        if (start >= 0 && end > start)
        {
            yield return text[start..(end + 1)];
        }
    }
}
