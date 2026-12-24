using System.Diagnostics;
using JobController.Contracts.Protocol;
using JobExecutor.Client;
using JobExecutor.Configuration;
using JobExecutor.Execution;
using Microsoft.Extensions.Options;

namespace JobExecutor.Hosting;

/// <summary>
/// The executor's main loop: register with the controller, then keep polling it with the current status,
/// starting whatever jobs it hands back and stopping whatever it asks to cancel.
/// </summary>
public sealed class PollingService(ControllerClient client, JobRunner runner, IOptions<ExecutorOptions> options, ILogger<PollingService> logger)
    : BackgroundService
{
    private static readonly TimeSpan MinimumPause = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MaximumBackoff = TimeSpan.FromSeconds(30);

    private readonly ExecutorOptions _options = options.Value;

    public DateTimeOffset? LastPollAt { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Executor '{Name}' polling {Url} (capacity {Capacity}).", _options.Name, _options.ControllerUrl, _options.MaxParallelTasks);

        var failures = 0;
        long? drainStarted = null;

        // Runs until shutdown has been requested and the running jobs have finished (or the grace period is over).
        while (!IsDrained(stoppingToken.IsCancellationRequested, ref drainStarted))
        {
            var draining = stoppingToken.IsCancellationRequested;
            var pollStarted = Stopwatch.GetTimestamp();
            var started = 0;
            try
            {
                if (!client.IsRegistered)
                {
                    if (draining)
                    {
                        logger.LogWarning("Shutting down while not registered; running jobs cannot report their result.");
                        break;
                    }

                    await client.RegisterAsync(stoppingToken);
                    logger.LogInformation("Registered with controller as {Id}.", client.ExecutorId);
                }

                var accepting = !draining && runner.ActiveCount < _options.MaxParallelTasks;
                var response = await client.PollAsync(
                    new PollRequest
                    {
                        Accepting = accepting,
                        Capacity = _options.MaxParallelTasks,
                        Running = [.. runner.Snapshot()],
                        Tags = [.. _options.Tags],
                        WaitSeconds = accepting ? _options.LongPollSeconds : 0,
                    },
                    draining ? CancellationToken.None : stoppingToken);

                LastPollAt = DateTimeOffset.UtcNow;
                failures = 0;
                foreach (var id in response.CancelJobIds)
                {
                    logger.LogInformation("Controller asked to cancel job {Id}.", id);
                    runner.Cancel(id);
                }

                foreach (var assignment in response.Jobs)
                {
                    logger.LogInformation("Starting job {Id}: {Name}", assignment.JobId, assignment.Name);
                    runner.Start(assignment);
                    started++;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                logger.LogDebug("Shutdown requested; draining {Count} running job(s).", runner.ActiveCount);
                continue; // the loop condition now sees the shutdown and drains
            }
            catch (UnauthorizedException)
            {
                logger.LogWarning("Controller does not recognise this executor; registering again.");
                client.ForgetRegistration();
                continue;
            }
            catch (Exception ex)
            {
                failures++;
                var backoff = TimeSpan.FromSeconds(Math.Min(_options.PollIntervalSeconds * failures, MaximumBackoff.TotalSeconds));
                logger.LogWarning("Cannot reach controller ({Message}); retrying in {Seconds}s (failure {Failures}).", ex.Message, backoff.TotalSeconds, failures);
                logger.LogDebug(ex, "Controller request failed.");
                await PauseAsync(backoff, stoppingToken);
                continue;
            }

            var pause = started > 0
                ? MinimumPause
                : TimeSpan.FromSeconds(_options.PollIntervalSeconds) - Stopwatch.GetElapsedTime(pollStarted);
            if (pause < MinimumPause)
            {
                pause = MinimumPause;
            }

            // A finishing job cuts the pause short so freed capacity is advertised right away. While draining, the
            // (already cancelled) stopping token must not be used or the pause would return immediately.
            await PauseAsync(pause, draining ? CancellationToken.None : stoppingToken, runner.Changed);
        }

        logger.LogInformation("Polling stopped; {Count} job(s) still running.", runner.ActiveCount);
        await runner.AbortAllAsync();
    }

    /// <summary>True once shutdown was requested and nothing is running any more, or the shutdown grace period has passed.</summary>
    private bool IsDrained(bool stopping, ref long? drainStarted)
    {
        if (!stopping)
        {
            return false;
        }

        drainStarted ??= Stopwatch.GetTimestamp();
        return runner.ActiveCount == 0
            || Stopwatch.GetElapsedTime(drainStarted.Value) >= TimeSpan.FromSeconds(_options.ShutdownGraceSeconds);
    }

    /// <summary>Waits for <paramref name="delay"/>, <paramref name="wake"/> or cancellation, whichever comes first, without throwing.</summary>
    private static async Task PauseAsync(TimeSpan delay, CancellationToken ct, Task? wake = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sleep = Task.Delay(delay, cts.Token);
        await Task.WhenAny(sleep, wake ?? sleep);
        await cts.CancelAsync(); // releases the timer of whichever task did not finish
    }
}
