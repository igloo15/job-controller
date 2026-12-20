using JobController.Abstractions;
using JobController.Execution;
using JobController.Models;
using Microsoft.Extensions.Logging;

namespace JobController.Scheduling;

/// <summary>
/// The sync pipeline: fetch the repository, load tasks, update the registry, mirror changes into Quartz, and start
/// <c>runOnStartup</c> tasks. Serialised, so the periodic loop and <see cref="IJobController.RefreshAsync"/> never overlap.
/// </summary>
internal sealed partial class RepositorySyncService(
    ITaskRepositorySource source,
    ITaskDefinitionLoader loader,
    TaskRegistry registry,
    QuartzTaskScheduler scheduler,
    TaskRunner runner,
    TimeProvider time,
    ILogger<RepositorySyncService> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private SyncStatus _status = new(null, null, null, null);
    private bool _loadedOnce;

    // True until a full Quartz reconcile has succeeded, and again after any failed incremental apply.
    private bool _needsFullReconcile = true;

    public SyncStatus Status => _status;

    public void Dispose() => _gate.Dispose();

    public async Task SyncAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var attempted = time.GetUtcNow();
            _status = _status with { LastAttempt = attempted };
            try
            {
                var snapshot = await source.SyncAsync(ct).ConfigureAwait(false);
                if (snapshot.Changed || !_loadedOnce || _needsFullReconcile)
                {
                    await LoadAndApplyAsync(snapshot, ct).ConfigureAwait(false);
                }

                _status = new SyncStatus(attempted, time.GetUtcNow(), snapshot.Revision, null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _status = _status with { LastError = ex.Message };
                LogFailed(logger, ex);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task LoadAndApplyAsync(RepositorySnapshot snapshot, CancellationToken ct)
    {
        var load = await loader.LoadAsync(snapshot, ct).ConfigureAwait(false);
        var diff = registry.Apply(snapshot, load);
        _loadedOnce = true;

        try
        {
            if (_needsFullReconcile)
            {
                await scheduler.ReconcileAllAsync(registry.Entries, ct).ConfigureAwait(false);
                _needsFullReconcile = false;
            }
            else if (!diff.IsEmpty)
            {
                await scheduler.ApplyAsync(diff, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            _needsFullReconcile = true; // retry from scratch on the next sync, even if the repository has not changed
            throw;
        }

        foreach (var entry in diff.Added.Where(e => e.Definition.Enabled && e.Definition.Schedule.RunOnStartup))
        {
            runner.TryStart(entry.Definition, RunTrigger.Startup, out _);
        }

        LogLoaded(logger, load.Tasks.Count, diff.Added.Count, diff.Changed.Count, diff.Removed.Count, load.Errors.Count);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded {Total} task(s): {Added} added, {Changed} changed, {Removed} removed, {Invalid} invalid")]
    private static partial void LogLoaded(ILogger logger, int total, int added, int changed, int removed, int invalid);

    [LoggerMessage(Level = LogLevel.Error, Message = "Repository sync failed; continuing with the last loaded tasks")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
