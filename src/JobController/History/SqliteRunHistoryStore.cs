using JobController.Execution;
using JobController.Models;
using JobController.Options;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobController.History;

/// <summary>
/// The library's own SQLite context. It is created directly and never registered in the host's DI container, so it cannot clash
/// with the host's own DbContexts. The schema is created with EnsureCreated (version 1); there are no migrations.
/// </summary>
internal sealed class JobControllerDbContext(DbContextOptions<JobControllerDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.ApplyJobControllerModel();
}

/// <summary>Default <see cref="JobController.Abstractions.IRunHistoryStore"/>: a SQLite file in <see cref="JobControllerOptions.StatePath"/>.</summary>
internal sealed partial class SqliteRunHistoryStore : EfRunHistoryStore, IDisposable
{
    private readonly string _databasePath;
    private readonly ILogger<SqliteRunHistoryStore> _logger;

    public SqliteRunHistoryStore(IOptions<JobControllerOptions> options, ILogger<SqliteRunHistoryStore> logger)
        : this(Path.Combine(StatePaths.Resolve(options.Value), "jobcontroller.db"), logger)
    {
    }

    private SqliteRunHistoryStore(string databasePath, ILogger<SqliteRunHistoryStore> logger)
        : base(CreateFactory(databasePath))
    {
        _databasePath = databasePath;
        _logger = logger;
    }

    private static Func<DbContext> CreateFactory(string databasePath)
    {
        var options = new DbContextOptionsBuilder<JobControllerDbContext>().UseSqlite($"Data Source={databasePath}").Options;
        return () => new JobControllerDbContext(options);
    }

    public override async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        await using var db = Create();
        await UpgradeLegacyTableNamesAsync(db, cancellationToken).ConfigureAwait(false);
        await db.Database.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        await VerifyTablesAsync(db, cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken).ConfigureAwait(false);
        LogOpened(_logger, _databasePath);
    }

    // Early builds named the tables Runs/RunLogs/PausedTasks. EnsureCreated does nothing for a database that already has tables, so
    // rename them (keeping the history) before it runs.
    private static async Task UpgradeLegacyTableNamesAsync(DbContext db, CancellationToken ct)
    {
        foreach (var (legacy, current) in new[] { ("Runs", "JobController_Runs"), ("RunLogs", "JobController_RunLogs"), ("PausedTasks", "JobController_PausedTasks") })
        {
            if (await TableExistsAsync(db, legacy, ct).ConfigureAwait(false) && !await TableExistsAsync(db, current, ct).ConfigureAwait(false))
            {
#pragma warning disable EF1002 // fixed identifiers from the list above, never user input
                await db.Database.ExecuteSqlRawAsync($"ALTER TABLE \"{legacy}\" RENAME TO \"{current}\"", ct).ConfigureAwait(false);
#pragma warning restore EF1002
            }
        }
    }

    private static async Task VerifyTablesAsync(DbContext db, CancellationToken ct)
    {
        foreach (var table in new[] { "JobController_Runs", "JobController_RunLogs", "JobController_PausedTasks" })
        {
            if (!await TableExistsAsync(db, table, ct).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    $"The run history database is missing the table '{table}' and cannot be repaired automatically. Delete jobcontroller.db in the state path to start fresh.");
            }
        }
    }

    private static async Task<bool> TableExistsAsync(DbContext db, string name, CancellationToken ct)
        => await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = {name}")
            .SingleAsync(ct).ConfigureAwait(false) > 0;

    public void Dispose() => SqliteConnection.ClearAllPools();

    [LoggerMessage(Level = LogLevel.Information, Message = "Run history database: {Path}")]
    private static partial void LogOpened(ILogger logger, string path);
}

/// <summary>
/// <see cref="JobController.Abstractions.IRunHistoryStore"/> backed by the host's own <typeparamref name="TDbContext"/>, through its
/// <see cref="IDbContextFactory{TContext}"/>. The host owns the schema: this store never creates or alters tables.
/// </summary>
internal sealed partial class HostDatabaseRunHistoryStore<TDbContext>(IDbContextFactory<TDbContext> factory, ILogger<HostDatabaseRunHistoryStore<TDbContext>> logger)
    : EfRunHistoryStore(() => factory.CreateDbContext())
    where TDbContext : DbContext
{
    public override async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await using var db = Create();
        try
        {
            // Touch every table so a missing migration fails here, with an actionable message, instead of on the first run.
            _ = await db.Set<RunRow>().AsNoTracking().AnyAsync(cancellationToken).ConfigureAwait(false);
            _ = await db.Set<LogRow>().AsNoTracking().AnyAsync(cancellationToken).ConfigureAwait(false);
            _ = await db.Set<PausedRow>().AsNoTracking().AnyAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new InvalidOperationException(
                $"The JobController tables are not available in {typeof(TDbContext).Name}. Call modelBuilder.ApplyJobControllerModel() in OnModelCreating " +
                "and add and apply a migration (dotnet ef migrations add AddJobController).", ex);
        }

        LogUsing(logger, typeof(TDbContext).Name);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Run history is stored in the host database context {Context}")]
    private static partial void LogUsing(ILogger logger, string context);
}
