using JobController.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.Scheduling;

/// <summary>Runs the first sync at host start (without blocking startup) and then re-syncs every <see cref="JobControllerOptions.SyncInterval"/>.</summary>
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
        if (interval <= TimeSpan.Zero)
        {
            return;
        }

        using var timer = new PeriodicTimer(interval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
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
