using Dfo.Server.Abstractions.Timing;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Abstractions.Telemetry;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Telemetry.Storage;

/// <summary>
/// Manages the independent SQLite database file (<c>dfo-telemetry.db</c>) used solely by telemetry.
/// Completely decoupled from the gameplay <c>SqliteDatabase</c> and <c>IDomainTransactionAccessor</c>.
/// </summary>
internal sealed class TelemetrySqliteDatabase
{
    private readonly object initGate = new();
    private readonly TelemetryOptions options;
    private readonly TimeProvider clock;
    private readonly ILogger<TelemetrySqliteDatabase> logger;

    private readonly string? pathError;

    private bool initialized;
    private bool available;
    private string? lastError;

    public TelemetrySqliteDatabase(
        TelemetryOptions options,
        [FromKeyedServices(InfrastructureTime.Key)] TimeProvider clock,
        ILogger<TelemetrySqliteDatabase> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        this.options = options;
        this.clock = clock;
        this.logger = logger;

        try
        {
            DatabasePath = Path.GetFullPath(options.DatabasePath);
            ConnectionString = new SqliteConnectionStringBuilder
            {
                DataSource = DatabasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = true,
            }.ToString();
        }
        catch (Exception error)
        {
            DatabasePath = options.DatabasePath;
            ConnectionString = string.Empty;
            pathError = error.Message;
            lastError = error.Message;
        }
    }

    public string DatabasePath { get; }

    public string ConnectionString { get; }

    public bool IsAvailable
    {
        get
        {
            lock (initGate)
            {
                return available;
            }
        }
    }

    public string? LastError
    {
        get
        {
            lock (initGate)
            {
                return lastError;
            }
        }
    }

    /// <summary>
    /// Ensures the telemetry SQLite file exists and matches <see cref="TelemetryDatabaseSchema.CurrentVersion"/>.
    /// Never throws: on failure, marks storage unavailable and logs a warning so the game server stays healthy.
    /// </summary>
    public bool EnsureInitialized()
    {
        lock (initGate)
        {
            if (initialized)
            {
                return available;
            }

            initialized = true;
            try
            {
                InitializeCore(allowArchiveAndRetry: options.ResetOnSchemaMismatch);
                available = true;
                lastError = null;
                logger.LogInformation(
                    "Telemetry SQLite database ready at {DatabasePath} (schemaVersion={SchemaVersion})",
                    DatabasePath,
                    TelemetryDatabaseSchema.CurrentVersion);
            }
            catch (Exception error)
            {
                available = false;
                lastError = error.Message;
                logger.LogWarning(
                    error,
                    "Telemetry SQLite database unavailable at {DatabasePath}; telemetry will continue in degraded mode without persistence.",
                    DatabasePath);
            }

            return available;
        }
    }

    public void RecordRuntimeError(string errorMessage)
    {
        lock (initGate)
        {
            lastError = errorMessage;
        }
    }

    public void ClearRuntimeError()
    {
        lock (initGate)
        {
            if (available)
            {
                lastError = null;
            }
        }
    }

    public void ReleaseConnectionPool()
    {
        if (string.IsNullOrEmpty(ConnectionString))
        {
            return;
        }

        using var poolTarget = new SqliteConnection(ConnectionString);
        SqliteConnection.ClearPool(poolTarget);
    }

    public async ValueTask<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(ConnectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            TelemetryDatabaseSchema.ConfigureConnectionPragmas(connection);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private void InitializeCore(bool allowArchiveAndRetry)
    {
        if (pathError is not null || string.IsNullOrEmpty(ConnectionString))
        {
            throw new InvalidOperationException(pathError ?? "Telemetry SQLite database path is invalid.");
        }

        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        try
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();

            var version = TelemetryDatabaseSchema.ReadUserVersion(connection);
            if (version == TelemetryDatabaseSchema.CurrentVersion)
            {
                TelemetryDatabaseSchema.EnableWalMode(connection);
                TelemetryDatabaseSchema.ConfigureConnectionPragmas(connection);
                return;
            }

            if (version == 0 && !TelemetryDatabaseSchema.HasAnyTables(connection))
            {
                TelemetryDatabaseSchema.InitializeFreshDatabase(connection);
                return;
            }

            if (!allowArchiveAndRetry)
            {
                throw new InvalidOperationException(
                    $"Telemetry SQLite schema version mismatch: expected {TelemetryDatabaseSchema.CurrentVersion}, found {version}.");
            }

            logger.LogWarning(
                "Telemetry SQLite schema version mismatch at {DatabasePath} (expected {Expected}, found {Actual}); archiving and recreating.",
                DatabasePath,
                TelemetryDatabaseSchema.CurrentVersion,
                version);
        }
        catch (SqliteException error) when (allowArchiveAndRetry)
        {
            logger.LogWarning(
                error,
                "Telemetry SQLite database at {DatabasePath} could not be opened; archiving and recreating.",
                DatabasePath);
        }

        ArchiveExistingDatabaseFiles();
        using var recreated = new SqliteConnection(ConnectionString);
        recreated.Open();
        TelemetryDatabaseSchema.InitializeFreshDatabase(recreated);
    }

    private void ArchiveExistingDatabaseFiles()
    {
        using (var poolTarget = new SqliteConnection(ConnectionString))
        {
            SqliteConnection.ClearPool(poolTarget);
        }

        var stamp = clock.GetUtcNow().ToString("yyyyMMddHHmmssfff");
        TryArchiveFile(DatabasePath, $"{DatabasePath}.bak.{stamp}");
        TryArchiveFile($"{DatabasePath}-wal", $"{DatabasePath}-wal.bak.{stamp}");
        TryArchiveFile($"{DatabasePath}-shm", $"{DatabasePath}-shm.bak.{stamp}");
    }

    private void TryArchiveFile(string source, string destination)
    {
        if (!File.Exists(source))
        {
            return;
        }

        File.Move(source, destination, overwrite: true);
    }
}
