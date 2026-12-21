using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace JobController;

/// <summary>
/// Names of the telemetry JobController emits, for wiring into OpenTelemetry:
/// <code>
/// builder.Services.AddOpenTelemetry()
///     .WithMetrics(m =&gt; m.AddMeter(JobControllerTelemetry.Name))
///     .WithTracing(t =&gt; t.AddSource(JobControllerTelemetry.Name));
/// </code>
/// Metrics: jobcontroller.runs, jobcontroller.run.duration, jobcontroller.runs.active, jobcontroller.runs.slow,
/// jobcontroller.runs.retries, jobcontroller.firings.skipped, jobcontroller.syncs, jobcontroller.sync.age.
/// </summary>
public static class JobControllerTelemetry
{
    /// <summary>The <see cref="Meter"/> and <see cref="ActivitySource"/> name.</summary>
    public const string Name = "JobController";

    internal static readonly Meter Meter = new(Name);
    internal static readonly ActivitySource Source = new(Name);

    internal static readonly Counter<long> Runs = Meter.CreateCounter<long>(
        "jobcontroller.runs", "{run}", "Finished runs, by task, final status and trigger.");

    internal static readonly Histogram<double> RunDuration = Meter.CreateHistogram<double>(
        "jobcontroller.run.duration", "s", "Wall-clock time from run start to finish, including retries and their delays.");

    internal static readonly UpDownCounter<long> ActiveRuns = Meter.CreateUpDownCounter<long>(
        "jobcontroller.runs.active", "{run}", "Runs currently pending or executing.");

    internal static readonly Counter<long> SlowRuns = Meter.CreateCounter<long>(
        "jobcontroller.runs.slow", "{run}", "Attempts that exceeded execution.warnAfter.");

    internal static readonly Counter<long> Retries = Meter.CreateCounter<long>(
        "jobcontroller.runs.retries", "{attempt}", "Attempts that failed and were retried.");

    internal static readonly Counter<long> Skipped = Meter.CreateCounter<long>(
        "jobcontroller.firings.skipped", "{firing}", "Firings that did not start a run, by reason (overlap, paused).");

    internal static readonly Counter<long> Syncs = Meter.CreateCounter<long>(
        "jobcontroller.syncs", "{sync}", "Repository syncs, by result (success, failure).");

    private static long _lastSuccessTicks;

    // Reports nothing until the first successful sync, then the seconds since the last one: alert when it grows.
    internal static readonly ObservableGauge<double> SyncAge = Meter.CreateObservableGauge(
        "jobcontroller.sync.age", () =>
        {
            var ticks = Interlocked.Read(ref _lastSuccessTicks);
            return ticks == 0 ? [] : new[] { new Measurement<double>((DateTimeOffset.UtcNow - new DateTimeOffset(ticks, TimeSpan.Zero)).TotalSeconds) };
        }, "s", "Seconds since the last successful repository sync.");

    internal static void MarkSyncSuccess(DateTimeOffset when) => Interlocked.Exchange(ref _lastSuccessTicks, when.UtcTicks);
}
