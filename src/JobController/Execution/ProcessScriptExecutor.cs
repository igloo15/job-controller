using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JobController.Abstractions;
using JobController.Models;
using Microsoft.Extensions.Logging;

namespace JobController.Execution;

/// <summary>
/// Runs a script in a child process (Python, Node/Bun) using the JSON contract described in docs/scripting.md:
/// payload on stdin, log lines on stderr, <c>{"output": ...}</c> as the last stdout line. Cancelling kills the whole process tree.
/// </summary>
internal abstract class ProcessScriptExecutor(ILoggerFactory loggers) : IScriptExecutor
{
    private const int MaxOutputChars = 4 * 1024 * 1024;
    private const int ErrorTailLines = 20;

    public abstract IReadOnlyCollection<ScriptLanguage> Languages { get; }

    /// <summary>Name used in error messages, e.g. "Python".</summary>
    protected abstract string Runtime { get; }

    /// <summary>The file passed to the interpreter after <see cref="LeadingArguments"/>: a bootstrap shim or a worker assembly.</summary>
    protected abstract string EntryPoint { get; }

    /// <summary>Name of the option that selects the interpreter, shown when it cannot be started.</summary>
    protected abstract string ExecutableOption { get; }

    protected abstract string Executable { get; }

    protected virtual IEnumerable<string> LeadingArguments => [];

    protected virtual void ConfigureEnvironment(IDictionary<string, string?> environment)
    {
    }

    public async Task<ScriptResult> ExecuteAsync(ScriptExecutionContext context, CancellationToken cancellationToken)
    {
        var log = ScriptSupport.CreateLog(loggers, context);
        var startInfo = new ProcessStartInfo(Executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(context.ScriptPath)!,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in LeadingArguments.Append(EntryPoint))
        {
            startInfo.ArgumentList.Add(arg);
        }

        ConfigureEnvironment(startInfo.Environment);

        using var process = new Process { StartInfo = startInfo };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new ScriptException(
                $"Could not start {Runtime} ('{Executable}'). Install it or set {ExecutableOption} to its path. ({ex.Message})", ex);
        }

        using var killOnCancel = cancellationToken.Register(static p => Kill((Process)p!), process);

        var stdout = ReadCappedAsync(process.StandardOutput);
        var tail = new Queue<string>();
        var stderr = PumpLogAsync(process.StandardError, log, tail);

        try
        {
            await process.StandardInput.WriteAsync(ScriptSupport.ContextJson(context)).ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The process exited before reading its input; its exit code and stderr explain why.
        }

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        var (output, truncated) = await stdout.ConfigureAwait(false);
        await stderr.ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        if (process.ExitCode != 0)
        {
            throw new ScriptException($"{Runtime} exited with code {process.ExitCode}.{FormatTail(tail)}");
        }

        if (truncated)
        {
            throw new ScriptException($"The script produced more than {MaxOutputChars:N0} characters of output.");
        }

        return new ScriptResult(ParseResult(output, tail));
    }

    private static string? ParseResult(string stdout, Queue<string> tail)
    {
        var last = stdout.Split('\n').LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
        try
        {
            if (last is not null)
            {
                using var doc = JsonDocument.Parse(last);
                if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("output", out var output))
                {
                    return output.ValueKind == JsonValueKind.Null ? null : output.GetRawText();
                }
            }
        }
        catch (JsonException)
        {
            // fall through to the contract error below
        }

        throw new ScriptException($"The script runtime did not return a result.{FormatTail(tail)}");
    }

    private static string FormatTail(Queue<string> tail)
        => tail.Count == 0 ? "" : $" Last output:{Environment.NewLine}{string.Join(Environment.NewLine, tail)}";

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // already exited
        }
    }

    private static async Task<(string Text, bool Truncated)> ReadCappedAsync(StreamReader reader)
    {
        var sb = new StringBuilder();
        var buffer = new char[8192];
        var truncated = false;
        int read;
        while ((read = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (sb.Length + read > MaxOutputChars)
            {
                truncated = true; // keep draining so the child never blocks on a full pipe
            }
            else
            {
                sb.Append(buffer, 0, read);
            }
        }

        return (sb.ToString(), truncated);
    }

    private static async Task PumpLogAsync(StreamReader reader, Scripting.ScriptLog log, Queue<string> tail)
    {
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (tail.Count >= ErrorTailLines)
            {
                tail.Dequeue();
            }

            tail.Enqueue(line);

            var (level, message) = ParseLine(line);
            log.Write(level, message);
        }
    }

    private static (LogLevel, string) ParseLine(string line)
    {
        var colon = line.IndexOf(": ", StringComparison.Ordinal);
        if (colon is > 0 and <= 5)
        {
            var level = line[..colon] switch
            {
                "DEBUG" => LogLevel.Debug,
                "INFO" => LogLevel.Information,
                "WARN" => LogLevel.Warning,
                "ERROR" => LogLevel.Error,
                _ => (LogLevel?)null,
            };
            if (level is { } l)
            {
                return (l, line[(colon + 2)..]);
            }
        }

        return (LogLevel.Information, line);
    }

    /// <summary>Extracts the embedded bootstrap scripts to disk once per process (interpreters need a real file).</summary>
    internal static class ShimStore
    {
        private static readonly Dictionary<string, string> Paths = [];

        public static string GetPath(string name)
        {
            lock (Paths)
            {
                if (Paths.TryGetValue(name, out var existing))
                {
                    return existing;
                }

                using var stream = typeof(ShimStore).Assembly.GetManifestResourceStream(name)
                    ?? throw new InvalidOperationException($"Embedded resource '{name}' is missing.");
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var bytes = ms.ToArray();

                var dir = Path.Combine(Path.GetTempPath(), "JobController", "shims", Convert.ToHexString(SHA256.HashData(bytes))[..16]);
                var path = Path.Combine(dir, name);

                // The folder name is a content hash, but /tmp is shared: re-verify the bytes so a pre-planted file is never executed.
                if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                {
                    Directory.CreateDirectory(dir);
                    var temp = path + "." + Guid.NewGuid().ToString("N");
                    File.WriteAllBytes(temp, bytes);
                    File.Move(temp, path, overwrite: true);
                }

                return Paths[name] = path;
            }
        }
    }
}
