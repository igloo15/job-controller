using JobController.Abstractions;
using JobController.Definitions;
using JobController.Models;
using JobController.Scheduling;

namespace JobController.Tests;

public class TaskRegistryTests
{
    private static readonly RepositorySnapshot Snap = new("/repo", "rev", true);
    private static string Dir(TaskDefinition def) => "/snap/" + def.Id;

    private static TaskLoadResult Load(IEnumerable<TaskDefinition> tasks, Dictionary<string, IReadOnlyList<string>>? errors = null)
        => new([.. tasks], errors ?? []);

    [Fact]
    public void Apply_ReportsAddedChangedRemoved()
    {
        var registry = new TaskRegistry(TimeProvider.System);
        var first = registry.Apply(Snap, Load([Tasks.Make("a"), Tasks.Make("b")]), Dir);
        Assert.Equal(["a", "b"], first.Added.Select(e => e.Definition.Id));

        var second = registry.Apply(Snap, Load([Tasks.Make("a", hash: "h2"), Tasks.Make("c")]), Dir);

        Assert.Equal(["c"], second.Added.Select(e => e.Definition.Id));
        Assert.Equal(["a"], second.Changed.Select(e => e.Definition.Id));
        Assert.Equal(["b"], second.Removed);
    }

    [Fact]
    public void Apply_UnchangedContent_KeepsScheduleAnchor()
    {
        var registry = new TaskRegistry(TimeProvider.System);
        registry.Apply(Snap, Load([Tasks.Make("a")]), Dir);
        var anchor = registry.Find("a")!.ScheduleBase;

        var diff = registry.Apply(Snap, Load([Tasks.Make("a") with { Revision = "newer" }]), Dir);

        Assert.True(diff.IsEmpty);
        Assert.Equal(anchor, registry.Find("a")!.ScheduleBase);
        Assert.Equal("newer", registry.Find("a")!.Definition.Revision);
    }

    [Fact]
    public void Apply_InvalidFolder_KeepsLastGoodVersion()
    {
        var registry = new TaskRegistry(TimeProvider.System);
        registry.Apply(Snap, Load([Tasks.Make("a")]), Dir);

        var diff = registry.Apply(Snap, Load([], new() { ["a"] = ["bad cron"] }), Dir);

        Assert.True(diff.IsEmpty);
        Assert.Equal(["bad cron"], registry.Find("a")!.Errors);
        Assert.Empty(registry.Invalid);
    }

    [Fact]
    public void Apply_InvalidFolder_WithNoPreviousVersion_IsListedAsInvalid()
    {
        var registry = new TaskRegistry(TimeProvider.System);

        registry.Apply(Snap, Load([], new() { ["broken"] = ["oops"] }), Dir);

        Assert.Empty(registry.Entries);
        Assert.Equal(["oops"], registry.Invalid["broken"]);
    }

    [Fact]
    public void Apply_RepositoryLevelError_ChangesNothing()
    {
        var registry = new TaskRegistry(TimeProvider.System);
        registry.Apply(Snap, Load([Tasks.Make("a")]), Dir);

        var diff = registry.Apply(Snap, Load([], new() { [YamlTaskDefinitionLoader.RepositoryErrorKey] = ["tasks folder gone"] }), Dir);

        Assert.True(diff.IsEmpty);
        Assert.NotNull(registry.Find("a"));
    }

    [Fact]
    public void DisabledTask_HasNoSchedule()
    {
        var registry = new TaskRegistry(TimeProvider.System);
        registry.Apply(Snap, Load([Tasks.Make("off", enabled: false)]), Dir);

        var from = DateTimeOffset.UtcNow;
        Assert.Empty(registry.GetSchedule(from, from.AddDays(2), 100));
        Assert.Null(registry.NextFireTime(registry.Find("off")!));
    }

    [Fact]
    public void GetSchedule_CronInTimeZone_AndIntervalAreMergedInTimeOrder()
    {
        var registry = new TaskRegistry(TimeProvider.System);
        registry.Apply(Snap, Load([
            Tasks.Make("daily", schedule: new TaskSchedule { Cron = "0 0 2 * * ?", TimeZone = "UTC" }),
            Tasks.Make("every6h", schedule: new TaskSchedule { Interval = TimeSpan.FromHours(6), StartAt = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero) }),
        ]), Dir);

        var start = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var result = registry.GetSchedule(start, start.AddDays(1), 100);

        Assert.Equal(
            [("every6h", 0), ("daily", 2), ("every6h", 6), ("every6h", 12), ("every6h", 18)],
            result.Select(o => (o.TaskId, o.FireTime.Hour)));
        Assert.True(result.SequenceEqual(result.OrderBy(o => o.FireTime)));
    }

    [Fact]
    public void GetSchedule_IsCapped_ToTheEarliestOccurrences()
    {
        var registry = new TaskRegistry(TimeProvider.System);
        var start = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        registry.Apply(Snap, Load([Tasks.Make("fast", schedule: new TaskSchedule { Interval = TimeSpan.FromSeconds(1), StartAt = start })]), Dir);

        var result = registry.GetSchedule(start, start.AddYears(1), 5);

        Assert.Equal(5, result.Count);
        Assert.Equal(start, result[0].FireTime);
        Assert.Equal(start.AddSeconds(4), result[4].FireTime);
    }

    [Fact]
    public void GetSchedule_RespectsEndAt()
    {
        var registry = new TaskRegistry(TimeProvider.System);
        var start = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        registry.Apply(Snap, Load([Tasks.Make("ends", schedule: new TaskSchedule
        {
            Interval = TimeSpan.FromHours(1),
            StartAt = start,
            EndAt = start.AddHours(2.5),
        })]), Dir);

        Assert.Equal(3, registry.GetSchedule(start, start.AddDays(1), 100).Count);
    }
}
