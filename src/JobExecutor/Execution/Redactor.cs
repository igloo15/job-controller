namespace JobExecutor.Execution;

/// <summary>Replaces secret values in text with <c>***</c>.</summary>
public sealed class Redactor(IEnumerable<string?> secrets)
{
    private readonly string[] _secrets = [.. secrets.Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).Distinct().OrderByDescending(s => s.Length)];

    public string Redact(string text)
    {
        foreach (var secret in _secrets)
        {
            text = text.Replace(secret, "***", StringComparison.Ordinal);
        }

        return text;
    }
}
