using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using JobController.Contracts.Jobs;
using JobController.Contracts.Protocol;
using JobExecutor.Configuration;

namespace JobExecutor.Execution;

/// <summary>
/// The information a job knows about itself. Tasks receive it as <c>JOB_*</c> environment variables and as
/// <c>context.json</c>/<c>context.lua</c> files; AI prompts (and task args/env) can embed it as <c>{{name}}</c>.
/// </summary>
public sealed partial class JobVariables
{
    private readonly ConcurrentDictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    public void Set(string name, string? value)
    {
        if (value is not null)
        {
            _values[name] = value;
        }
    }

    public IReadOnlyDictionary<string, string> Snapshot() => new SortedDictionary<string, string>(_values, StringComparer.Ordinal);

    /// <summary>The name a variable has in a job's environment: <c>started_at</c> → <c>JOB_STARTED_AT</c>.</summary>
    public static string EnvName(string name)
    {
        var upper = new string([.. name.Select(c => char.IsLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_')]);
        return upper.StartsWith("JOB_", StringComparison.Ordinal) ? upper : "JOB_" + upper;
    }

    /// <summary>The variables known when the executor starts the job.</summary>
    public static JobVariables Create(JobAssignment assignment, ExecutorOptions options, Guid? executorId, DateTimeOffset startedAt, string workspace, string repoDir)
    {
        var job = assignment.Job;
        var v = new JobVariables();
        v.Set("job_id", assignment.JobId.ToString());
        v.Set("job_name", assignment.Name);
        v.Set("job_kind", job.Kind.ToString().ToLowerInvariant());
        v.Set("job_attempt", assignment.Attempt.ToString(CultureInfo.InvariantCulture));
        v.Set("job_max_attempts", job.MaxAttempts.ToString(CultureInfo.InvariantCulture));
        v.Set("job_priority", job.Priority.ToString(CultureInfo.InvariantCulture));
        v.Set("job_tags", string.Join(",", job.Tags));
        v.Set("job_timeout_seconds", TimeoutPolicy.Resolve(options, job.TimeoutSeconds, null, job.Kind == JobKind.Ai ? "ai" : null).TotalSeconds.ToString("0", CultureInfo.InvariantCulture));

        var utc = startedAt.ToUniversalTime();
        v.Set("started_at", utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
        v.Set("started_date", utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        v.Set("started_time", utc.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
        v.Set("started_unix", utc.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        if (assignment.CreatedAt != default)
        {
            var created = assignment.CreatedAt.ToUniversalTime();
            v.Set("created_at", created.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            v.Set("queued_seconds", Math.Max(0, (int)(utc - created).TotalSeconds).ToString(CultureInfo.InvariantCulture));
        }

        v.Set("executor_name", options.Name);
        v.Set("executor_id", executorId?.ToString());
        v.Set("executor_tags", string.Join(",", options.Tags));

        v.Set("trigger", job.Trigger ?? "unspecified");
        v.Set("submitted_by", job.SubmittedBy ?? "unspecified");
        foreach (var (key, value) in job.Metadata)
        {
            v.Set("meta." + key, value);
        }

        v.Set("repo_url", StripCredentials(job.Repository.Url));
        v.Set("repo_ref", job.Repository.Ref ?? "default");
        v.Set("workspace", workspace);
        v.Set("repo_dir", repoDir);
        return v;
    }

    /// <summary>
    /// Replaces <c>{{name}}</c> and <c>{{name|default}}</c>. <c>\{{name}}</c> yields the literal text. Names are case-insensitive,
    /// <paramref name="extra"/> wins over the job's variables, <c>now</c>/<c>today</c> are read at render time. Unknown names are left as they are
    /// and reported in <paramref name="unresolved"/>. Substituted values are never re-scanned.
    /// </summary>
    public string Render(string text, IReadOnlyDictionary<string, string>? extra, out List<string> unresolved)
    {
        var missing = new List<string>();
        var now = DateTimeOffset.UtcNow;
        var result = Placeholder().Replace(text, m =>
        {
            if (m.Groups["esc"].Success)
            {
                return m.Value[1..];
            }

            var name = m.Groups["name"].Value;
            if (extra is not null && extra.TryGetValue(name, out var e))
            {
                return e;
            }

            if (_values.TryGetValue(name, out var value))
            {
                return value;
            }

            if (name.Equals("now", StringComparison.OrdinalIgnoreCase))
            {
                return now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            }

            if (name.Equals("today", StringComparison.OrdinalIgnoreCase))
            {
                return now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }

            if (m.Groups["default"].Success)
            {
                return m.Groups["default"].Value.Trim();
            }

            missing.Add(name);
            return m.Value;
        });
        unresolved = missing;
        return result;
    }

    /// <summary>Flat values as JSON with the <c>meta.*</c> entries grouped under <c>meta</c>.</summary>
    public string ToJson(IReadOnlyDictionary<string, string>? extra = null)
    {
        var (flat, meta) = Split(extra);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            foreach (var (k, v) in flat)
            {
                w.WriteString(k, v);
            }

            w.WriteStartObject("meta");
            foreach (var (k, v) in meta)
            {
                w.WriteString(k, v);
            }

            w.WriteEndObject();
            w.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>The same data as a Lua chunk: <c>local ctx = dofile(os.getenv("JOB_CONTEXT_LUA"))</c>.</summary>
    public string ToLua(IReadOnlyDictionary<string, string>? extra = null)
    {
        var (flat, meta) = Split(extra);
        var sb = new StringBuilder("return {\n");
        foreach (var (k, v) in flat)
        {
            sb.Append("  ").Append(LuaKey(k)).Append(" = ").Append(LuaString(v)).Append(",\n");
        }

        sb.Append("  meta = {\n");
        foreach (var (k, v) in meta)
        {
            sb.Append("    [").Append(LuaString(k)).Append("] = ").Append(LuaString(v)).Append(",\n");
        }

        return sb.Append("  },\n}\n").ToString();
    }

    private (SortedDictionary<string, string> Flat, SortedDictionary<string, string> Meta) Split(IReadOnlyDictionary<string, string>? extra)
    {
        var all = new Dictionary<string, string>(_values, StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in extra ?? new Dictionary<string, string>())
        {
            all[k] = v;
        }

        var flat = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var meta = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (k, v) in all)
        {
            if (k.StartsWith("meta.", StringComparison.OrdinalIgnoreCase))
            {
                meta[k[5..]] = v;
            }
            else
            {
                flat[k] = v;
            }
        }

        return (flat, meta);
    }

    private static string LuaKey(string k) => "[" + LuaString(k) + "]";

    private static string LuaString(string s) => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal) + "\"";

    private static string StripCredentials(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.UserInfo))
        {
            return new UriBuilder(uri) { UserName = "", Password = "" }.Uri.ToString();
        }

        return url;
    }

    [GeneratedRegex(@"(?<esc>\\)?\{\{\s*(?<name>[A-Za-z0-9_.\-]+)\s*(?:\|(?<default>[^}]*))?\}\}")]
    private static partial Regex Placeholder();
}
