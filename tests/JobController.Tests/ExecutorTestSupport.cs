using System.Diagnostics;
using JobController.Abstractions;
using JobController.Models;
using JobController.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JobController.Tests;

internal sealed class CapturingLoggerFactory : ILoggerFactory
{
    public List<(string Category, LogLevel Level, string Message)> Entries { get; } = [];

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    public IEnumerable<string> Messages(LogLevel level) => Entries.Where(e => e.Level == level).Select(e => e.Message);

    private sealed class Logger(CapturingLoggerFactory owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (owner.Entries)
            {
                owner.Entries.Add((category, logLevel, formatter(state, exception)));
            }
        }
    }
}

/// <summary>Writes a script into a temp task folder and runs it through an executor, the way TaskRunner would.</summary>
internal sealed class ScriptHarness : IDisposable
{
    private readonly TempDirectory _dir = new();

    public CapturingLoggerFactory Logs { get; } = new();

    public JobControllerOptions Options { get; } = new();

    public void Dispose() => _dir.Dispose();

    public Task<ScriptResult> RunAsync(
        IScriptExecutor executor, ScriptLanguage language, string fileName, string code,
        Dictionary<string, object?>? parameters = null, CancellationToken ct = default)
    {
        _dir.Write(fileName, code);
        var task = Tasks.Make("script-task") with
        {
            Script = new ScriptReference(language, fileName),
            Parameters = parameters ?? [],
        };
        var context = new ScriptExecutionContext(
            task, _dir.Combine(fileName), Guid.NewGuid(), Attempt: 2, RunTrigger.Manual, new ServiceCollection().BuildServiceProvider());
        return executor.ExecuteAsync(context, ct);
    }

    public static bool Available(string executable, string versionArg = "--version")
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(executable, versionArg)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            });
            p!.WaitForExit(5000);
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
