namespace JobController.Models;

/// <summary>State of the most recent repository synchronisation, for health checks and diagnostics.</summary>
/// <param name="LastAttempt">When the last sync started, or null before the first.</param>
/// <param name="LastSuccess">When the last sync completed successfully.</param>
/// <param name="Revision">Commit currently loaded.</param>
/// <param name="LastError">Message of the last failure; null when the last attempt succeeded.</param>
public sealed record SyncStatus(DateTimeOffset? LastAttempt, DateTimeOffset? LastSuccess, string? Revision, string? LastError);
