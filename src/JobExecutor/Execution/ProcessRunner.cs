using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace JobExecutor.Execution;

/// <summary>Runs a child process, streaming its output line by line, and kills its whole tree on cancellation.</summary>
public static class ProcessRunner
{
    private static readonly TimeSpan KillGrace = TimeSpan.FromSeconds(5);

    public static async Task<ProcessResult> RunAsync(
        string fileName,
        IEnumerable<string> args,
        string workingDirectory,
        IReadOnlyDictionary<string, string?> env,
        Action<string> onStdout,
        Action<string> onStderr,
        int maxCaptureChars,
        ILogger logger,
        CancellationToken ct)
    {
        var info = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
        {
            info.ArgumentList.Add(arg);
        }

        // Job processes must never see the executor's own configuration (registration token, ...).
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("Executor__", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            info.Environment.Remove(key);
        }

        foreach (var (key, value) in env)
        {
            if (value is null)
            {
                info.Environment.Remove(key);
            }
            else
            {
                info.Environment[key] = value;
            }
        }

        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException($"Cannot start '{fileName}': {ex.Message}", ex);
        }

        logger.LogDebug("Started {FileName} (pid {Pid}) in {Directory}.", fileName, process.Id, workingDirectory);
        process.StandardInput.Close();

        // Each stream has exactly one reader task, so the captured text needs no lock.
        var captured = new StringBuilder();
        var stdout = PumpAsync(process.StandardOutput, line =>
        {
            if (captured.Length < maxCaptureChars)
            {
                captured.Append(line, 0, Math.Min(line.Length, maxCaptureChars - captured.Length)).Append('\n');
            }

            onStdout(line);
        });
        var stderr = PumpAsync(process.StandardError, onStderr);
        var output = Task.WhenAll(stdout, stderr);

        try
        {
            await process.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            logger.LogDebug("Cancelled {FileName} (pid {Pid}); killing its process tree.", fileName, process.Id);
            await KillAsync(process, output, logger);
            throw;
        }

        await output; // the process has exited: wait until its last output line has been delivered
        logger.LogDebug("{FileName} (pid {Pid}) exited with code {ExitCode}.", fileName, process.Id, process.ExitCode);
        return new ProcessResult(process.ExitCode, captured.ToString());
    }

    private static async Task PumpAsync(StreamReader reader, Action<string> onLine)
    {
        while (await reader.ReadLineAsync() is { } line)
        {
            onLine(line);
        }
    }

    private static async Task KillAsync(Process process, Task output, ILogger logger)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            logger.LogDebug("Process {Pid} had already exited when it was killed.", process.Id);
        }

        try
        {
            await Task.WhenAll(process.WaitForExitAsync(CancellationToken.None), output).WaitAsync(KillGrace);
        }
        catch (TimeoutException)
        {
            logger.LogWarning("Process {Pid} or its output pipes were still open {Seconds}s after it was killed.", process.Id, KillGrace.TotalSeconds);
        }
    }
}
