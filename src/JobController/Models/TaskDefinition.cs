namespace JobController.Models;

/// <summary>A task as declared by a <c>task.yaml</c> file in the tasks repository.</summary>
public sealed record TaskDefinition
{
    /// <summary>Unique, stable identifier. Defaults to the task folder name.</summary>
    public required string Id { get; init; }

    /// <summary>Human readable name.</summary>
    public required string Name { get; init; }

    public string? Description { get; init; }

    /// <summary>Disabled tasks are loaded and visible through the API but never scheduled.</summary>
    public bool Enabled { get; init; } = true;

    public IReadOnlyList<string> Tags { get; init; } = [];

    public required TaskSchedule Schedule { get; init; }

    public required ScriptReference Script { get; init; }

    public ExecutionSettings Execution { get; init; } = new();

    /// <summary>Static parameters handed to the script as its input.</summary>
    public IReadOnlyDictionary<string, object?> Parameters { get; init; } = new Dictionary<string, object?>();

    /// <summary>Repository-relative folder the task was loaded from.</summary>
    public required string Path { get; init; }

    /// <summary>Commit the definition was loaded at.</summary>
    public string? Revision { get; init; }

    /// <summary>SHA-256 over <c>task.yaml</c> and the script bytes. Used to detect which tasks changed between syncs.</summary>
    public string? ContentHash { get; init; }
}

/// <summary>When a task fires. Exactly one of <see cref="Cron"/> or <see cref="Interval"/> is set.</summary>
public sealed record TaskSchedule
{
    /// <summary>Quartz cron expression (6 or 7 fields, includes seconds).</summary>
    public string? Cron { get; init; }

    /// <summary>Fixed repeat interval.</summary>
    public TimeSpan? Interval { get; init; }

    /// <summary>IANA or Windows time zone id used to evaluate <see cref="Cron"/>. Defaults to UTC.</summary>
    public string TimeZone { get; init; } = "UTC";

    public DateTimeOffset? StartAt { get; init; }

    public DateTimeOffset? EndAt { get; init; }

    /// <summary>Also run once when the task is first loaded.</summary>
    public bool RunOnStartup { get; init; }
}

/// <summary>Points at the script file of a task.</summary>
public sealed record ScriptReference(ScriptLanguage Language, string File);

/// <summary>Per-task execution policy.</summary>
public sealed record ExecutionSettings
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Allow a new run to start while a previous run is still active.</summary>
    public bool AllowOverlap { get; init; }

    public RetryPolicy Retry { get; init; } = new();
}

public sealed record RetryPolicy
{
    /// <summary>Total attempts including the first. 1 means no retries.</summary>
    public int MaxAttempts { get; init; } = 1;

    public TimeSpan Delay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Multiplier applied to <see cref="Delay"/> after each failed attempt.</summary>
    public double BackoffFactor { get; init; } = 1.0;
}
