using Microsoft.Data.Sqlite;

namespace Dfo.Server.Telemetry.Storage;

internal static class TelemetryDatabaseSchema
{
    public const int CurrentVersion = 1;

    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS telemetry_events (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            received_at_utc TEXT NOT NULL,
            received_at_unix_ms INTEGER NOT NULL,
            selector INTEGER NOT NULL,
            message_type_code INTEGER NOT NULL,
            message_type_name TEXT NOT NULL,
            category INTEGER NOT NULL,
            connection_id TEXT NOT NULL,
            listener_port INTEGER NOT NULL,
            account_id INTEGER NULL,
            character_id INTEGER NULL,
            session_state TEXT NULL,
            sequence INTEGER NOT NULL,
            body_length INTEGER NOT NULL,
            body_truncated INTEGER NOT NULL,
            parse_status INTEGER NOT NULL,
            schema_version INTEGER NOT NULL,
            summary TEXT NULL,
            payload_json TEXT NULL,
            raw_hex TEXT NULL,
            parse_error TEXT NULL,
            source_tag TEXT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_telemetry_events_time
            ON telemetry_events (received_at_unix_ms DESC);
        CREATE INDEX IF NOT EXISTS ix_telemetry_events_type_time
            ON telemetry_events (message_type_code, received_at_unix_ms DESC);
        CREATE INDEX IF NOT EXISTS ix_telemetry_events_account_time
            ON telemetry_events (account_id, received_at_unix_ms DESC);
        CREATE INDEX IF NOT EXISTS ix_telemetry_events_status_time
            ON telemetry_events (parse_status, received_at_unix_ms DESC);

        CREATE TABLE IF NOT EXISTS telemetry_hourly_rollups (
            bucket_start_unix_ms INTEGER NOT NULL,
            bucket_start_utc TEXT NOT NULL,
            message_type_code INTEGER NOT NULL,
            message_type_name TEXT NOT NULL,
            category INTEGER NOT NULL,
            metric_name TEXT NOT NULL,
            sample_count INTEGER NOT NULL,
            sum_value REAL NOT NULL,
            min_value REAL NOT NULL,
            max_value REAL NOT NULL,
            PRIMARY KEY (bucket_start_unix_ms, message_type_code, metric_name)
        );

        CREATE INDEX IF NOT EXISTS ix_telemetry_rollups_time
            ON telemetry_hourly_rollups (bucket_start_unix_ms DESC);
        CREATE INDEX IF NOT EXISTS ix_telemetry_rollups_category_time
            ON telemetry_hourly_rollups (category, bucket_start_unix_ms DESC);
        """;

    public static void ConfigureConnectionPragmas(SqliteConnection connection)
    {
        using var pragma = connection.CreateCommand();
        pragma.CommandText = """
            PRAGMA busy_timeout = 5000;
            PRAGMA synchronous = NORMAL;
            PRAGMA temp_store = MEMORY;
            """;
        pragma.ExecuteNonQuery();
    }

    public static void EnableWalMode(SqliteConnection connection)
    {
        using var pragma = connection.CreateCommand();
        pragma.CommandText = """
            PRAGMA busy_timeout = 5000;
            PRAGMA journal_mode = WAL;
            """;
        pragma.ExecuteNonQuery();
    }

    public static int ReadUserVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    public static bool HasAnyTables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }

    public static void InitializeFreshDatabase(SqliteConnection connection)
    {
        using (var vacuum = connection.CreateCommand())
        {
            vacuum.CommandText = "PRAGMA auto_vacuum = INCREMENTAL;";
            vacuum.ExecuteNonQuery();
        }

        EnableWalMode(connection);
        ConfigureConnectionPragmas(connection);

        using var tx = connection.BeginTransaction();
        using (var ddl = connection.CreateCommand())
        {
            ddl.Transaction = tx;
            ddl.CommandText = SchemaSql;
            ddl.ExecuteNonQuery();
        }

        using (var version = connection.CreateCommand())
        {
            version.Transaction = tx;
            version.CommandText = $"PRAGMA user_version = {CurrentVersion};";
            version.ExecuteNonQuery();
        }

        tx.Commit();
    }
}
