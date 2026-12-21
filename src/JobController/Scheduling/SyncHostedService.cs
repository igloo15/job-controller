using JobController.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.Scheduling;

/// <summary>
/// Runs the first sync at host start (without blocking startup), then re-syncs every <see cref="JobControllerOptions.SyncInterval"/>
/// and whenever one is requested (webhook, <c>IJobController.RequestRefresh</c>). A zero interval disables polling but still serves requests.
/// </summary>
internal sealed class SyncHostedService(
    RepositorySyncService sync,
    IOptions<JobControllerOptions> options,
    TimeProvider time,
    ILogger<SyncHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await TrySyncAsync(stoppingToken).ConfigureAwait(false);

        var interval = options.Value.SyncInterval;
        using var timer = interval > TimeSpan.Zero ? new PeriodicTimer(interval, time) : null;

        // Each wait is kept until it completes: PeriodicTimer allows one outstanding wait, and a fresh one per loop would leak.
        Task<bool>? tick = null;
        Task<bool>? request = null;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                tick ??= timer is null ? Task.Delay(Timeout.Infinite, stoppingToken).ContinueWith(_ => false, TaskScheduler.Default) : timer.WaitForNextTickAsync(stoppingToken).AsTask();
                request ??= sync.Requests.WaitToReadAsync(stoppingToken).AsTask();

                await Task.WhenAny(tick, request).ConfigureAwait(false);
                if (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                if (tick.IsCompleted)
                {
                    tick = null;
                }

                if (request.IsCompleted)
                {
                    request = null;
                    while (sync.Requests.TryRead(out _))
                    {
                    }
                }

                await TrySyncAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // host is stopping
        }
    }

    private async Task TrySyncAsync(CancellationToken ct)
    {
        try
        {
            await sync.SyncAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // RepositorySyncService already logged it and recorded it in SyncStatus; keep the loop alive.
            logger.LogDebug(ex, "Sync attempt failed");
        }
    }
}
