namespace JobController.Execution;

/// <summary>Masks secret values in text before it is logged, stored or returned. Values shorter than 3 characters are ignored to avoid masking ordinary text.</summary>
internal sealed class Redactor
{
    public const string Mask = "***";

    public static Redactor None { get; } = new([]);

    private readonly string[] _values;

    public Redactor(IEnumerable<string> secrets)
        => _values = [.. secrets.Where(s => s.Length >= 3).Distinct(StringComparer.Ordinal).OrderByDescending(s => s.Length)];

    public string? Apply(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        foreach (var value in _values)
        {
            text = text.Replace(value, Mask, StringComparison.Ordinal);
        }

        return text;
    }
}
