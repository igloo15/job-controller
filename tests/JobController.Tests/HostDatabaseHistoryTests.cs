using JobController.Abstractions;
using JobController.History;
using JobController.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace JobController.Tests;

public sealed class HostDatabaseHistoryTests : IDisposable
{
    private sealed class Customer
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";
    }

    private sealed class HostDbContext(DbContextOptions<HostDbContext> options) : DbContext(options)
    {
        public DbSet<Customer> Customers => Set<Customer>();

        protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyJobControllerModel(tablePrefix: "Jc_");
    }

    private readonly TempDirectory _dir = new();

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _dir.Dispose();
    }

    private ServiceProvider Build(bool createSchema)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContextFactory<HostDbContext>(o => o.UseSqlite($"Data Source={_dir.Combine("host.db")}"));
        var provider = services.BuildServiceProvider();
        if (createSchema)
        {
            using var db = provider.GetRequiredService<IDbContextFactory<HostDbContext>>().CreateDbContext();
            db.Database.EnsureCreated(); // stands in for the host's applied migration
        }

        return provider;
    }

    private static HostDatabaseRunHistoryStore<HostDbContext> Store(ServiceProvider p)
        => new(p.GetRequiredService<IDbContextFactory<HostDbContext>>(), NullLogger<HostDatabaseRunHistoryStore<HostDbContext>>.Instance);

    [Fact]
    public async Task StoresHistory_InTheHostsTables_NextToItsOwnData()
    {
        await using var provider = Build(createSchema: true);
        var store = Store(provider);
        await store.InitializeAsync(default);

        var run = new TaskRun { RunId = Guid.NewGuid(), TaskId = "a", Status = TaskRunStatus.Succeeded, Trigger = RunTrigger.Manual, StartedAt = DateTimeOffset.UtcNow, Output = "1" };
        await store.SaveRunAsync(run, [new RunLogEntry(DateTimeOffset.UtcNow, LogLevel.Information, "hi", 1)], default);
        await store.SetPausedAsync("a", true, default);

        Assert.Equal(run.RunId, Assert.Single(await store.LoadRecentRunsAsync(10, default)).RunId);
        Assert.Equal("hi", Assert.Single(await store.GetRunLogsAsync(run.RunId, default)).Message);
        Assert.Equal(["a"], await store.LoadPausedTasksAsync(default));

        await using var db = provider.GetRequiredService<IDbContextFactory<HostDbContext>>().CreateDbContext();
        db.Customers.Add(new Customer { Name = "x" });
        await db.SaveChangesAsync();
        var tables = await db.Database.SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type='table'").ToListAsync();
        Assert.Contains("Jc_Runs", tables);
        Assert.Contains("Jc_RunLogs", tables);
        Assert.Contains("Jc_PausedTasks", tables);
        Assert.Contains("Customers", tables);
    }

    [Fact]
    public async Task Initialize_WithoutMigration_FailsWithActionableMessage()
    {
        await using var provider = Build(createSchema: false);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Store(provider).InitializeAsync(default));

        Assert.Contains("ApplyJobControllerModel", ex.Message);
        Assert.Contains("migration", ex.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AddJobControllerHistory_ReplacesTheDefaultStore_InEitherOrder(bool before)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContextFactory<HostDbContext>(o => o.UseSqlite("Data Source=:memory:"));
        if (before)
        {
            services.AddJobControllerHistory<HostDbContext>();
        }

        services.AddJobController(o => o.Repository.Url = "https://example.com/t.git");
        if (!before)
        {
            services.AddJobControllerHistory<HostDbContext>();
        }

        using var provider = services.BuildServiceProvider();
        Assert.IsType<HostDatabaseRunHistoryStore<HostDbContext>>(provider.GetRequiredService<IRunHistoryStore>());
    }
}
