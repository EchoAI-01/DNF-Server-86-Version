using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.Telemetry;
using Dfo.Server.Telemetry.Ingress;
using Dfo.Server.Telemetry.Parsers;
using Dfo.Server.Telemetry.Processing;
using Dfo.Server.Telemetry.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Telemetry.Tests;

[Trait("Category", "Unit")]
public sealed class TelemetrySqliteStoreAndWorkerTests : IDisposable
{
    private readonly string tempDir = Path.Combine(
        Path.GetTempPath(),
        "dfo-telemetry-tests-" + Guid.NewGuid().ToString("N"));

    private static readonly NetworkConnectionContext TestConnection = new(
        new NetworkConnectionId("game:sqlite-1"),
        NetworkEndpointKind.Game,
        10011);

    private readonly List<string> createdDatabases = [];

    public TelemetrySqliteStoreAndWorkerTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        foreach (var dbPath in createdDatabases)
        {
            ClearPoolFor(dbPath);
        }

        try
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore transient Windows file lock on cleanup.
        }
    }

    private static void ClearPoolFor(string dbPath)
    {
        using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(dbPath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
        }.ToString());
        SqliteConnection.ClearPool(conn);
    }

    private string RegisterDb(string fileName)
    {
        var path = Path.Combine(tempDir, fileName);
        createdDatabases.Add(path);
        return path;
    }

    [Fact]
    public async Task Worker_PersistsParsedUnparsedParseFailedTruncatedAndRollups()
    {
        var dbPath = RegisterDb("dfo-telemetry.db");
        var fixedNow = new DateTimeOffset(2026, 8, 27, 14, 25, 0, TimeSpan.Zero);
        var clock = new FixedTimeProvider(fixedNow);
        var options = new TelemetryOptions
        {
            DatabasePath = dbPath,
            BatchSize = 16,
            FlushIntervalMs = 50,
            MaxBodyBytes = 64,
            DefaultRawHexCaptureBytes = 8,
            ShutdownDrainTimeoutMs = 3000,
        };

        TelemetryRouteRegistration[] routes =
        [
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GameRuntimeTingStatistic, TelemetryCategory.Runtime),
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GameFpsPerformanceStatistic, TelemetryCategory.Performance),
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GameClientHardwareDetail, TelemetryCategory.Hardware),
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GameCeraQuery, TelemetryCategory.Runtime, TelemetryStorageMode.AggregateOnly),
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GamePi, TelemetryCategory.Diagnostic),
        ];

        var resolver = new StaticSessionResolver(clock, accountId: 77, characterId: 888);
        var pipeline = new GameTelemetryPipeline(options, routes, resolver, clock, NullLogger<GameTelemetryPipeline>.Instance);
        var database = new TelemetrySqliteDatabase(options, clock, NullLogger<TelemetrySqliteDatabase>.Instance);
        var store = new TelemetrySqliteStore(database);
        var query = new TelemetryQueryService(store, pipeline);
        ITelemetryPayloadParser[] parsers =
        [
            new RuntimeTingStatisticParser(),
            new ClientHardwareDetailParser(),
            new CeraQueryParser(),
            new ThrowingParser(ClientMessageType.GamePi),
        ];

        var worker = new TelemetryBackgroundService(
            pipeline, parsers, store, options, clock, NullLogger<TelemetryBackgroundService>.Instance);

        await worker.StartAsync(CancellationToken.None);

        // 1. Two parsed RuntimeTingStatistic events -> rollup min/max/sum/count check.
        Assert.True(pipeline.TryAccept(0x01, 0x02B3, 0, 1, 1, true, [10], TestConnection));
        Assert.True(pipeline.TryAccept(0x01, 0x02B3, 0, 2, 2, true, [30], TestConnection));

        // 2. Unparsed event (no parser registered for 0x02EF) with 12-byte body -> raw hex bounded to 8 bytes (16 hex chars).
        Assert.True(pipeline.TryAccept(0x01, 0x02EF, 0, 3, 3, true, [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11], TestConnection));

        // 3. ParseFailed via parser returning Failed (wrong length for 0x01DD).
        Assert.True(pipeline.TryAccept(0x01, 0x01DD, 0, 4, 4, true, [0xDE, 0xAD], TestConnection));

        // 4. ParseFailed via parser throwing an unexpected exception (0x011B) -> worker must stay alive.
        Assert.True(pipeline.TryAccept(0x01, 0x011B, 0, 5, 5, true, [0x01, 0x02], TestConnection));

        // 5. Truncated payload (> MaxBodyBytes=64).
        Assert.True(pipeline.TryAccept(0x01, 0x02EF, 0, 6, 6, true, new byte[100], TestConnection));

        // 6. AggregateOnly route (0x003F) -> rollup only, no raw event row.
        Assert.True(pipeline.TryAccept(0x01, 0x003F, 0, 7, 7, true, [], TestConnection));

        // Graceful shutdown must drain every queued item before returning.
        await worker.StopAsync(CancellationToken.None);

        Assert.True(File.Exists(dbPath));

        var health = query.GetHealth();
        var allEvents = await query.QueryEventsAsync(new TelemetryEventQuery { Limit = 50 });
        Assert.True(
            allEvents.Count == 6,
            $"Expected 6 persisted telemetry events, got {allEvents.Count}. Health={health}");

        var tingEvents = await query.QueryEventsAsync(new TelemetryEventQuery
        {
            MessageTypeCode = 0x02B3,
            AccountId = 77,
            CharacterId = 888,
            ParseStatus = TelemetryParseStatus.Parsed,
        });
        Assert.Equal(2, tingEvents.Count);

        var unparsed = await query.QueryEventsAsync(new TelemetryEventQuery
        {
            MessageTypeCode = 0x02EF,
            ParseStatus = TelemetryParseStatus.Unparsed,
        });
        var unparsedEvent = Assert.Single(unparsed);
        Assert.Equal("0001020304050607", unparsedEvent.RawHex);

        var parseFailed = await query.QueryEventsAsync(new TelemetryEventQuery
        {
            ParseStatus = TelemetryParseStatus.ParseFailed,
        });
        Assert.Equal(2, parseFailed.Count);
        Assert.Contains(parseFailed, e => e.MessageTypeCode == 0x01DD && e.RawHex == "DEAD");
        Assert.Contains(parseFailed, e => e.MessageTypeCode == 0x011B && e.ParseError == "boom");

        var truncated = await query.QueryEventsAsync(new TelemetryEventQuery
        {
            ParseStatus = TelemetryParseStatus.Truncated,
        });
        var truncatedEvent = Assert.Single(truncated);
        Assert.True(truncatedEvent.BodyTruncated);
        Assert.Equal(100, truncatedEvent.BodyLength);

        var tingRollups = await query.QueryHourlyRollupsAsync(new TelemetryRollupQuery
        {
            MessageTypeCode = 0x02B3,
            MetricName = "ting_value",
        });
        var tingMetric = Assert.Single(tingRollups);
        Assert.Equal(2, tingMetric.SampleCount);
        Assert.Equal(40.0, tingMetric.SumValue);
        Assert.Equal(10.0, tingMetric.MinValue);
        Assert.Equal(30.0, tingMetric.MaxValue);

        var ceraRollups = await query.QueryHourlyRollupsAsync(new TelemetryRollupQuery
        {
            MessageTypeCode = 0x003F,
            MetricName = "event_count",
        });
        Assert.Equal(1, Assert.Single(ceraRollups).SampleCount);

        Assert.True(health.StorageAvailable);
        Assert.Equal(7, health.TotalAccepted);
        Assert.Equal(7, health.TotalProcessed);
        Assert.Equal(3, health.TotalParsed);
        Assert.Equal(1, health.TotalUnparsed);
        Assert.Equal(2, health.TotalParseFailed);
        Assert.Equal(1, health.TotalTruncated);
        Assert.Equal(0, health.TotalWriteFailures);
        Assert.NotNull(health.LastFlushUtc);
    }

    [Fact]
    public async Task Store_TtlCleanupDeletesOnlyExpiredRowsAndRollups()
    {
        var dbPath = RegisterDb("ttl.db");
        var now = new DateTimeOffset(2026, 8, 27, 12, 0, 0, TimeSpan.Zero);
        var options = new TelemetryOptions { DatabasePath = dbPath };
        var database = new TelemetrySqliteDatabase(options, new FixedTimeProvider(now), NullLogger<TelemetrySqliteDatabase>.Instance);
        var store = new TelemetrySqliteStore(database);
        Assert.True(store.Initialize());

        PreparedTelemetryEvent MakeEvent(DateTimeOffset at) => new(
            ReceivedAtUtc: at,
            Selector: 0x01,
            MessageTypeCode: 0x02B3,
            MessageTypeName: nameof(ClientMessageType.GameRuntimeTingStatistic),
            Category: TelemetryCategory.Runtime,
            StorageMode: TelemetryStorageMode.ParsedOnly,
            ConnectionId: "game:1",
            ListenerPort: 10011,
            AccountId: 1,
            CharacterId: 2,
            SessionState: "InGame",
            Sequence: 1,
            BodyLength: 1,
            BodyTruncated: false,
            ParseStatus: TelemetryParseStatus.Parsed,
            SchemaVersion: 1,
            Summary: "value=1",
            PayloadJson: "{\"value\":1}",
            RawHex: null,
            ParseError: null,
            SourceTag: "test",
            Metrics: [new("event_count", 1.0)]);

        await store.WriteBatchAsync([MakeEvent(now.AddDays(-100)), MakeEvent(now.AddDays(-20)), MakeEvent(now.AddDays(-1))], CancellationToken.None);

        var (deletedEvents, deletedRollups) = await store.CleanupExpiredAsync(
            now, rawRetentionDays: 14, rollupRetentionDays: 90, CancellationToken.None);

        Assert.Equal(2, deletedEvents);
        Assert.Equal(1, deletedRollups);

        var remainingEvents = await store.QueryEventsAsync(new TelemetryEventQuery { Limit = 10 }, CancellationToken.None);
        Assert.Single(remainingEvents);

        var remainingRollups = await store.QueryHourlyRollupsAsync(new TelemetryRollupQuery { Limit = 10 }, CancellationToken.None);
        Assert.Equal(2, remainingRollups.Count);
    }

    [Fact]
    public void Database_ArchivesAndRecreatesOnSchemaMismatchOrCorruption_AndDegradesWhenDisabled()
    {
        var mismatchPath = RegisterDb("mismatch.db");
        using (var conn = new SqliteConnection($"Data Source={mismatchPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE legacy(x INT); PRAGMA user_version = 99;";
            cmd.ExecuteNonQuery();
            SqliteConnection.ClearPool(conn);
        }

        var clock = new FixedTimeProvider(new DateTimeOffset(2026, 8, 27, 10, 0, 0, TimeSpan.Zero));
        var noResetDb = new TelemetrySqliteDatabase(
            new TelemetryOptions { DatabasePath = mismatchPath, ResetOnSchemaMismatch = false },
            clock,
            NullLogger<TelemetrySqliteDatabase>.Instance);
        Assert.False(noResetDb.EnsureInitialized());
        Assert.False(noResetDb.IsAvailable);
        Assert.NotNull(noResetDb.LastError);

        var resetDb = new TelemetrySqliteDatabase(
            new TelemetryOptions { DatabasePath = mismatchPath, ResetOnSchemaMismatch = true },
            clock,
            NullLogger<TelemetrySqliteDatabase>.Instance);
        Assert.True(resetDb.EnsureInitialized());
        Assert.True(resetDb.IsAvailable);
        Assert.NotEmpty(Directory.GetFiles(tempDir, "mismatch.db.bak.*"));

        // Corrupt non-SQLite file recovery.
        var corruptPath = RegisterDb("corrupt.db");
        File.WriteAllText(corruptPath, "definitely not a sqlite database header");
        var corruptDb = new TelemetrySqliteDatabase(
            new TelemetryOptions { DatabasePath = corruptPath, ResetOnSchemaMismatch = true },
            clock,
            NullLogger<TelemetrySqliteDatabase>.Instance);
        Assert.True(corruptDb.EnsureInitialized());
        Assert.NotEmpty(Directory.GetFiles(tempDir, "corrupt.db.bak.*"));
    }

    [Fact]
    public void Database_UnwritablePathDegradesGracefullyWithoutThrowing()
    {
        // Create a file where a directory is expected so SQLite cannot open/create the DB.
        var blockerFile = Path.Combine(tempDir, "blocker");
        File.WriteAllText(blockerFile, "not a directory");
        var impossiblePath = Path.Combine(blockerFile, "dfo-telemetry.db");

        var db = new TelemetrySqliteDatabase(
            new TelemetryOptions { DatabasePath = impossiblePath, ResetOnSchemaMismatch = true },
            TimeProvider.System,
            NullLogger<TelemetrySqliteDatabase>.Instance);

        Assert.False(db.EnsureInitialized());
        Assert.False(db.IsAvailable);
        Assert.NotNull(db.LastError);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class StaticSessionResolver(TimeProvider clock, int accountId, int characterId) : ITelemetrySessionContextResolver
    {
        public TelemetrySessionResolution Resolve(NetworkConnectionContext connection) =>
            TelemetrySessionResolution.Accepted(new TelemetrySessionSnapshot(
                clock.GetUtcNow(),
                connection.ConnectionId,
                10011,
                new AccountId(accountId),
                new CharacterId(characterId),
                OnlineUserState.CharacterActive));
    }

    private sealed class ThrowingParser(ClientMessageType messageType) : ITelemetryPayloadParser
    {
        public ClientMessageType MessageType => messageType;
        public int SchemaVersion => 1;
        public TelemetryParseOutcome Parse(ReadOnlySpan<byte> body) => throw new InvalidOperationException("boom");
    }
}
