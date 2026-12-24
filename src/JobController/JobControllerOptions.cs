namespace JobController;

/// <summary>Settings for the control plane.</summary>
public sealed class JobControllerOptions
{
    /// <summary>
    /// Shared secret executors present when they register (like a GitLab runner registration token).
    /// Required unless <see cref="AllowUnauthenticatedRegistration"/> is set.
    /// </summary>
    public string? RegistrationToken { get; set; }

    /// <summary>Lets any caller register as an executor. Only for development or a fully trusted network.</summary>
    public bool AllowUnauthenticatedRegistration { get; set; }

    /// <summary>An executor that has not polled for this long is marked offline and its jobs are re-queued or failed.</summary>
    public TimeSpan OfflineAfter { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// A job the controller believes is running on an executor, but that the executor stops reporting,
    /// is treated as lost once it has been silent this long.
    /// </summary>
    public TimeSpan LostJobGrace { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Upper bound on how long a poll request is held open waiting for work.</summary>
    public TimeSpan MaxLongPoll { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>How often offline executors are detected and old data pruned.</summary>
    public TimeSpan SweepInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Finished jobs older than this are removed from the store.</summary>
    public TimeSpan JobRetention { get; set; } = TimeSpan.FromHours(24);

    /// <summary>Executors offline for longer than this are forgotten.</summary>
    public TimeSpan ExecutorRetention { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Maximum log lines kept per job; later lines are dropped.</summary>
    public int MaxLogLinesPerJob { get; set; } = 5000;
}
