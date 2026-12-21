using System.Threading.Channels;
using JobController.Abstractions;
using JobController.Definitions;
using JobController.Execution;
using JobController.Models;
using JobController.Options;
using JobController.Runs;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.Scheduling;

/// <summary>
/// The sync pipeline: fetch the repository, load tasks, snapshot changed ones, update the registry, mirror changes into Quartz,
/// and start <c>runOnStartup</c> tasks. Serialised, so the periodic loop, webhooks and <see cref="IJobController.RefreshAsync"/>
/// never overlap. Also restores persisted history and pause state on first use.
/// </summary>
internal sealed partial class RepositorySyncService(
    ITaskRepositorySource source,
    ITaskDefinitionLoader loader,
    TaskRegistry registry,
    QuartzTaskScheduler scheduler,
    TaskRunner runner,
    TaskSnapshotStore snapshots,
    IRunHistoryStore history,
    InMemoryRunStore runs,
    TaskControlState control,
    IEnumerable<IRunListener> listeners,
    IOptions<JobControllerOptions> options,
    TimeProvider time,
    ILogger<RepositorySyncService> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Channel<bool> _requests = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly JobControllerOptions _options = options.Value;
    private SyncStatus _status = new(null, null, null, null);
    private bool _initialized;
    private bool _loadedOnce;

    // True until a full Quartz reconcile has succeeded, and again after any failed incremental apply.
    private bool _needsFullReconcile = true;

    public SyncStatus Status => _status;

    /// <summary>Completes when someone has asked for a sync (webhook, API). Requests made meanwhile coalesce into one.</summary>
    public ChannelReader<bool> Requests => _requests.Reader;

    /// <summary>Asks the background loop to sync soon and returns immediately.</summary>
    public void RequestSync() => _requests.Writer.TryWrite(true);

    public async Task SyncAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await InitializeAsync(ct).ConfigureAwait(false);

            var attempted = time.GetUtcNow();
            _status = _status with { LastAttempt = attempted };
            using var activity = JobControllerTelemetry.Source.StartActivity("jobcontroller.sync");
            try
            {
                var snapshot = await source.SyncAsync(ct).ConfigureAwait(false);
                if (snapshot.Changed || !_loadedOnce || _needsFullReconcile)
                {
                    await LoadAndApplyAsync(snapshot, ct).ConfigureAwait(false);
                }

                _status = new SyncStatus(attempted, time.GetUtcNow(), snapshot.Revision, null);
                JobControllerTelemetry.MarkSyncSuccess(_status.LastSuccess!.Value);
                JobControllerTelemetry.Syncs.Add(1, new KeyValuePair<string, object?>("result", "success"));
                activity?.SetTag("jobcontroller.revision", snapshot.Revision);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _status = _status with { LastError = ex.Message };
                LogFailed(logger, ex);
                JobControllerTelemetry.Syncs.Add(1, new KeyValuePair<string, object?>("result", "failure"));
                activity?.SetStatus(System.Diagnostics.ActivityStatusCode.Error, ex.Message);

                if (!_loadedOnce)
                {
                    await RestoreFromSnapshotsAsync(ct).ConfigureAwait(false);
                }

                await NotifySyncFailedAsync(ex).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task InitializeAsync(CancellationToken ct)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        try
        {
            await history.InitializeAsync(ct).ConfigureAwait(false);
            runs.Seed(await history.LoadRecentRunsAsync(_options.RunHistoryPerTask, ct).ConfigureAwait(false));
            control.Load(await history.LoadPausedTasksAsync(ct).ConfigureAwait(false));
            await history.PurgeAsync(_options.History.RetainFor, _options.History.MaxRunsPerTask, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // History is best effort: tasks must keep running even if the database is unusable.
            LogHistoryUnavailable(logger, ex);
        }
    }

    private async Task LoadAndApplyAsync(RepositorySnapshot snapshot, CancellationToken ct)
    {
        var load = await loader.LoadAsync(snapshot, ct).ConfigureAwait(false);
        if (!_loadedOnce)
        {
            // After a restart a folder that is invalid *now* has no in-memory previous version: fall back to its saved snapshot.
            var failed = load.Errors.Keys.Where(k => k != YamlTaskDefinitionLoader.RepositoryErrorKey);
            registry.Seed(await RestoreAsync(failed, ct).ConfigureAwait(false));
        }

        var diff = registry.Apply(snapshot, load, def =>
            snapshots.Materialize(Path.GetFileName(def.Path), def.ContentHash!, Path.Combine(snapshot.RootPath, def.Path)));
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
            if (control.IsPaused(entry.Definition.Id))
            {
                JobControllerTelemetry.Skipped.Add(1, new("task", entry.Definition.Id), new("reason", "paused"));
                continue;
            }

            runner.TryStart(entry, RunTrigger.Startup, out _);
        }

        LogLoaded(logger, load.Tasks.Count, diff.Added.Count, diff.Changed.Count, diff.Removed.Count, load.Errors.Count);
    }

    /// <summary>The repository is unreachable and nothing has loaded yet (e.g. a restart during a git outage): run from the last saved snapshots.</summary>
    private async Task RestoreFromSnapshotsAsync(CancellationToken ct)
    {
        try
        {
            var entries = await RestoreAsync(snapshots.Folders(), ct).ConfigureAwait(false);
            if (entries.Count == 0)
            {
                return;
            }

            registry.Seed(entries);
            await scheduler.ReconcileAllAsync(registry.Entries, ct).ConfigureAwait(false);
            _needsFullReconcile = false;
            LogRestored(logger, entries.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRestoreFailed(logger, ex);
        }
    }

    private async Task<List<TaskEntry>> RestoreAsync(IEnumerable<string> folders, CancellationToken ct)
    {
        var entries = new List<TaskEntry>();
        var tasksPath = _options.TasksPath.Trim('/', '\\');
        foreach (var folder in folders)
        {
            if (snapshots.Latest(folder) is not { } dir)
            {
                continue;
            }

            var relative = tasksPath.Length == 0 ? folder : $"{tasksPath}/{folder}";
            var problems = new List<string>();
            var def = await YamlTaskDefinitionLoader.LoadFolderAsync(dir, folder, relative, "snapshot", problems, ct).ConfigureAwait(false);
            if (def is not null)
            {
                entries.Add(registry.CreateEntry(def, dir));
            }
        }

        return entries;
    }

    private async Task NotifySyncFailedAsync(Exception ex)
    {
        foreach (var listener in listeners)
        {
            try
            {
                await listener.OnSyncFailedAsync(_status, ex, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception listenerError)
            {
                LogListenerFailed(logger, listener.GetType().Name, listenerError);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Loaded {Total} task(s): {Added} added, {Changed} changed, {Removed} removed, {Invalid} invalid")]
    private static partial void LogLoaded(ILogger logger, int total, int added, int changed, int removed, int invalid);

    [LoggerMessage(Level = LogLevel.Error, Message = "Repository sync failed; continuing with the last loaded tasks")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The repository is unreachable; running {Count} task(s) from their last saved snapshots")]
    private static partial void LogRestored(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not restore tasks from saved snapshots")]
    private static partial void LogRestoreFailed(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The run history store is unavailable; history, logs and pause state will not be persisted")]
    private static partial void LogHistoryUnavailable(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Run listener {Listener} failed")]
    private static partial void LogListenerFailed(ILogger logger, string listener, Exception exception);
}
