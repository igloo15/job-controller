using JobController.Models;
using Microsoft.EntityFrameworkCore;

namespace JobController;

internal sealed class RunRow
{
    public Guid RunId { get; set; }
    public string TaskId { get; set; } = "";
    public int Status { get; set; }
    public int Trigger { get; set; }
    public long StartedTicks { get; set; }
    public long? CompletedTicks { get; set; }
    public int Attempt { get; set; }
    public string? Revision { get; set; }
    public string? Output { get; set; }
    public string? Error { get; set; }
}

internal sealed class LogRow
{
    public long Id { get; set; }
    public Guid RunId { get; set; }
    public long TimeTicks { get; set; }
    public int Level { get; set; }
    public string Message { get; set; } = "";
    public int Attempt { get; set; }
}

internal sealed class PausedRow
{
    public string TaskId { get; set; } = "";
    public long ChangedTicks { get; set; }
}

/// <summary>Adds the JobController tables to a host's own EF Core model. See <c>AddJobControllerHistory&lt;TDbContext&gt;</c>.</summary>
public static class JobControllerModelBuilderExtensions
{
    /// <summary>
    /// Maps the run history tables (<c>{prefix}Runs</c>, <c>{prefix}RunLogs</c>, <c>{prefix}PausedTasks</c>) into the host's model.
    /// Call it from <c>OnModelCreating</c>, then add a migration. Timestamps are stored as UTC ticks (<c>bigint</c>) so ordering and
    /// purging behave the same on every provider.
    /// </summary>
    /// <param name="modelBuilder">The host's model builder.</param>
    /// <param name="schema">Optional database schema for the tables.</param>
    /// <param name="tablePrefix">Prefix for the table names; defaults to <c>JobController_</c>.</param>
    /// <returns>The same builder, for chaining.</returns>
    public static ModelBuilder ApplyJobControllerModel(this ModelBuilder modelBuilder, string? schema = null, string tablePrefix = "JobController_")
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(tablePrefix);

        modelBuilder.Entity<RunRow>(e =>
        {
            e.ToTable(tablePrefix + "Runs", schema);
            e.HasKey(r => r.RunId);
            e.HasIndex(r => new { r.TaskId, r.StartedTicks });
            e.Property(r => r.TaskId).HasMaxLength(64);
        });
        modelBuilder.Entity<LogRow>(e =>
        {
            e.ToTable(tablePrefix + "RunLogs", schema);
            e.HasKey(l => l.Id);
            e.HasIndex(l => l.RunId);
        });
        modelBuilder.Entity<PausedRow>(e =>
        {
            e.ToTable(tablePrefix + "PausedTasks", schema);
            e.HasKey(p => p.TaskId);
            e.Property(p => p.TaskId).HasMaxLength(64);
        });
        return modelBuilder;
    }
}
