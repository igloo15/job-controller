using JobController.Abstractions;
using JobController.Definitions;
using JobController.Models;
using Quartz;

namespace JobController.Scheduling;

/// <summary>A loaded task plus the unscheduled trigger used to answer "when does it fire?" without touching Quartz.</summary>
/// <param name="Definition">The task as loaded.</param>
/// <param name="ScheduleBase">Anchor passed to <see cref="TriggerFactory.Build"/>; kept stable across reloads of an unchanged task.</param>
/// <param name="Preview">Null for disabled tasks.</param>
/// <param name="Errors">Why the newest version of this task's folder was rejected while this older version keeps running.</param>
/// <param name="Directory">Absolute path of the immutable snapshot the task executes from (never the live git working tree).</param>
internal sealed record TaskEntry(
    TaskDefinition Definition, DateTimeOffset ScheduleBase, ITrigger? Preview, IReadOnlyList<string> Errors, string Directory);

internal sealed record RegistryDiff(IReadOnlyList<TaskEntry> Added, IReadOnlyList<TaskEntry> Changed, IReadOnlyList<string> Removed)
{
    public static RegistryDiff Empty { get; } = new([], [], []);

    public bool IsEmpty => Added.Count == 0 && Changed.Count == 0 && Removed.Count == 0;
}

/// <summary>
/// The current task set. Reads are lock-free (an immutable snapshot is swapped atomically); <see cref="Apply"/> must be
/// called by one writer at a time, which <see cref="RepositorySyncService"/> guarantees.
/// </summary>
internal sealed class TaskRegistry(TimeProvider time)
{
    private sealed record State(
        string RootPath,
        IReadOnlyDictionary<string, TaskEntry> Tasks,
        IReadOnlyDictionary<string, IReadOnlyList<string>> Invalid);

    private volatile State _state = new("", new Dictionary<string, TaskEntry>(), new Dictionary<string, IReadOnlyList<string>>());

    public string RootPath => _state.RootPath;

    public IReadOnlyCollection<TaskEntry> Entries => _state.Tasks.Values.OrderBy(e => e.Definition.Id, StringComparer.Ordinal).ToArray();

    /// <summary>Folders that failed validation and have no earlier valid version, keyed by folder name.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Invalid => _state.Invalid;

    public TaskEntry? Find(string taskId) => _state.Tasks.GetValueOrDefault(taskId);

    /// <summary>
    /// Replaces the task set with a freshly loaded one and reports what changed.
    /// A task whose folder became invalid keeps running at its last good version; a repository-level failure changes nothing.
    /// </summary>
    /// <param name="snapshot">The checked-out repository the tasks were loaded from.</param>
    /// <param name="load">The result of loading it.</param>
    /// <param name="materialize">Copies a new or changed task into the snapshot store and returns the snapshot directory.</param>
    public RegistryDiff Apply(RepositorySnapshot snapshot, TaskLoadResult load, Func<TaskDefinition, string> materialize)
    {
        var previous = _state;
        if (load.Errors.ContainsKey(YamlTaskDefinitionLoader.RepositoryErrorKey))
        {
            return RegistryDiff.Empty;
        }

        var now = time.GetUtcNow();
        var next = new Dictionary<string, TaskEntry>(StringComparer.Ordinal);
        var added = new List<TaskEntry>();
        var changed = new List<TaskEntry>();

        foreach (var def in load.Tasks)
        {
            if (!previous.Tasks.TryGetValue(def.Id, out var old))
            {
                var entry = Create(def, now, materialize(def));
                next[def.Id] = entry;
                added.Add(entry);
            }
            else if (old.Definition.ContentHash == def.ContentHash)
            {
                // Same content: keep the trigger and its anchor so the schedule does not shift on every commit.
                next[def.Id] = old with { Definition = def, Errors = [] };
            }
            else
            {
                var entry = Create(def, now, materialize(def));
                next[def.Id] = entry;
                changed.Add(entry);
            }
        }

        var invalid = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var (folder, errors) in load.Errors)
        {
            var survivor = previous.Tasks.Values.FirstOrDefault(
                e => Path.GetFileName(e.Definition.Path) == folder && !next.ContainsKey(e.Definition.Id));
            if (survivor is not null)
            {
                next[survivor.Definition.Id] = survivor with { Errors = errors };
            }
            else
            {
                invalid[folder] = errors;
            }
        }

        var removed = previous.Tasks.Keys.Where(id => !next.ContainsKey(id)).ToArray();
        _state = new State(snapshot.RootPath, next, invalid);
        return new RegistryDiff(added, changed, removed);
    }

    /// <summary>Adds previously saved versions of tasks (restored from snapshots after a restart) so a broken newest commit has something to fall back on.</summary>
    public void Seed(IEnumerable<TaskEntry> entries)
    {
        var state = _state;
        var tasks = new Dictionary<string, TaskEntry>(state.Tasks, StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            tasks.TryAdd(entry.Definition.Id, entry);
        }

        _state = state with { Tasks = tasks };
    }

    public IReadOnlyList<ScheduledOccurrence> GetSchedule(DateTimeOffset start, DateTimeOffset end, int max, Func<string, bool>? include = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(max);
        var result = new List<ScheduledOccurrence>();
        foreach (var entry in _state.Tasks.Values)
        {
            if (entry.Preview is null || include?.Invoke(entry.Definition.Id) == false)
            {
                continue;
            }

            // Each task contributes at most `max` of its earliest firings, so the global earliest `max` are always included.
            var count = 0;
            var fire = entry.Preview.GetFireTimeAfter(start.AddTicks(-1));
            while (fire is { } t && t < end && count++ < max)
            {
                result.Add(new ScheduledOccurrence(entry.Definition.Id, t));
                fire = entry.Preview.GetFireTimeAfter(t);
            }
        }

        result.Sort(static (a, b) =>
        {
            var c = a.FireTime.CompareTo(b.FireTime);
            return c != 0 ? c : string.CompareOrdinal(a.TaskId, b.TaskId);
        });
        return result.Count > max ? result.GetRange(0, max) : result;
    }

    public DateTimeOffset? NextFireTime(TaskEntry entry) => entry.Preview?.GetFireTimeAfter(time.GetUtcNow());

    /// <summary>Builds an entry for a definition restored from a snapshot directory.</summary>
    public TaskEntry CreateEntry(TaskDefinition def, string directory) => Create(def, time.GetUtcNow(), directory);

    private static TaskEntry Create(TaskDefinition def, DateTimeOffset scheduleBase, string directory)
        => new(def, scheduleBase, def.Enabled ? TriggerFactory.Build(def, scheduleBase) : null, [], directory);
}
