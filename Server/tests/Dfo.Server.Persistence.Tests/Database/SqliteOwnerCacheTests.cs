using Dfo.Server.Application.Transactions;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;
using Dfo.Server.Testing;

namespace Dfo.Server.Persistence.Tests.Database;

/// <summary>
/// Reads the executor keys by owner: answered again until a row they could have come from changes,
/// however it changes.
/// </summary>
public sealed class SqliteOwnerCacheTests : IAsyncDisposable
{
    private const string ReadLevel = "SELECT level FROM characters WHERE character_id=@id";
    private const string ReadFollower = "SELECT v FROM probe_followers WHERE character_id=@id";
    private const string ReadShared = "SELECT v FROM probe_shared";
    private const string ReadItems = """
        SELECT i.appearance_item_id FROM item_slots s JOIN items i ON i.item_uid=s.core_uid
        WHERE s.owner_scope='character' AND s.owner_id=@id ORDER BY s.slot_index
        """;
    private readonly string path = Path.Combine(Path.GetTempPath(), $"dfo-owner-cache-{Guid.NewGuid():N}.db");
    private readonly string connectionString;

    public SqliteOwnerCacheTests()
    {
        this.connectionString = new SqliteConnectionStringBuilder { DataSource = this.path }.ToString();
        CharacterDatabaseSchema.Ensure(this.connectionString);
        this.External("""
            INSERT INTO characters(character_id,account_id,name,level) VALUES(1,1,'first',10),(2,1,'second',20);
            CREATE TABLE probe_followers(character_id INTEGER PRIMARY KEY, v INTEGER NOT NULL);
            INSERT INTO probe_followers VALUES(1,10),(2,20);
            CREATE TRIGGER probe_follow AFTER UPDATE OF level ON characters BEGIN
                UPDATE probe_followers SET v=NEW.level WHERE character_id=NEW.character_id;
            END;
            CREATE TABLE probe_shared(v INTEGER NOT NULL);
            INSERT INTO probe_shared VALUES(5);
            """);
    }

    [Fact]
    public async Task AReadKeptForAnOwnerIsAnsweredAgainInLaterJobs()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var first = await TestGameplay.RunAsync(() => OwnedAsync(database, ReadLevel, 1).AsTask());
        var second = await TestGameplay.RunAsync(() => OwnedAsync(database, ReadLevel, 1).AsTask());

        Assert.Equal(10L, first);
        Assert.Equal(10L, second);
        Assert.Equal(1L, Cache(database).Hits);
    }

    [Fact]
    public async Task AnOwnersWriteIsReadAtOnceAndAnotherOwnersLeavesWhatWasKept()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var (changed, untouched) = await TestGameplay.RunAsync(async () =>
        {
            await OwnedAsync(database, ReadLevel, 1);
            await OwnedAsync(database, ReadLevel, 2);
            await CommitAsync(scope, database, "UPDATE characters SET level=42 WHERE character_id=1");
            return (await OwnedAsync(database, ReadLevel, 1), await OwnedAsync(database, ReadLevel, 2));
        });

        Assert.Equal(42L, changed);
        Assert.Equal(20L, untouched);
        Assert.Equal(1L, Cache(database).Hits);
    }

    [Fact]
    public async Task ARowTheSchemasOwnTriggerChangesIsReadAtOnce()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var seen = await TestGameplay.RunAsync(async () =>
        {
            await OwnedAsync(database, ReadFollower, 1);
            await CommitAsync(scope, database, "UPDATE characters SET level=42 WHERE character_id=1");
            return await OwnedAsync(database, ReadFollower, 1);
        });

        Assert.Equal(42L, seen);
    }

    [Fact]
    public async Task ADeletedRowIsReadAsGone()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var seen = await TestGameplay.RunAsync(async () =>
        {
            await OwnedAsync(database, ReadFollower, 1);
            await CommitAsync(scope, database, "DELETE FROM probe_followers WHERE character_id=1");
            return await OwnedAsync(database, ReadFollower, 1);
        });

        Assert.Null(seen);
    }

    [Fact]
    public async Task AnyChangeToATableHoldingNoOwnerIsReadAtOnceByEveryOwner()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var seen = await TestGameplay.RunAsync(async () =>
        {
            await OwnedAsync(database, ReadShared, 1);
            await CommitAsync(scope, database, "UPDATE probe_shared SET v=6");
            return await OwnedAsync(database, ReadShared, 1);
        });

        Assert.Equal(6L, seen);
    }

    /// <remarks>The read in between saw the write the use case then took back.</remarks>
    [Fact]
    public async Task WhatAUseCaseRolledBackIsNotAnsweredAfterwards()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var (during, after) = await TestGameplay.RunAsync(async () =>
        {
            object? during;
            await using (var lease = scope.Begin())
            {
                await database.ExecuteAsync("UPDATE characters SET level=7 WHERE character_id=1", _ => { },
                    CancellationToken.None);
                during = await OwnedAsync(database, ReadLevel, 1);
                // Left without committing, which rolls it back.
            }
            return (during, await OwnedAsync(database, ReadLevel, 1));
        });

        Assert.Equal(7L, during);
        Assert.Equal(10L, after);
    }

    /// <remarks>An item holds no owner of its own; it belongs to whoever's slot holds it.</remarks>
    [Fact]
    public async Task AnItemChangedIsReadAtOnceByWhoeverHoldsIt()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        this.External($"""
            INSERT INTO items(item_uid,item_core,appearance_item_id) VALUES(100,zeroblob(82),1);
            INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count)
            VALUES('character',1,0,0,'world',100,100,1);
            """);

        var seen = await TestGameplay.RunAsync(async () =>
        {
            await OwnedAsync(database, ReadItems, 1);
            await CommitAsync(scope, database, "UPDATE items SET appearance_item_id=2 WHERE item_uid=100");
            return await OwnedAsync(database, ReadItems, 1);
        });

        Assert.Equal(2L, seen);
    }

    /// <remarks>Only the ledger's own connection reports what it changes; another can commit only
    /// between batches.</remarks>
    [Fact]
    public async Task WhatAnotherConnectionCommittedIsReadByTheNextBatch()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        await TestGameplay.RunAsync(() => OwnedAsync(database, ReadLevel, 1).AsTask());
        this.External("UPDATE characters SET level=43 WHERE character_id=1");
        var seen = await TestGameplay.RunAsync(() => OwnedAsync(database, ReadLevel, 1).AsTask());

        Assert.Equal(43L, seen);
        Assert.Equal(1L, SqliteResidentConnections.For(database.ConnectionString)!.Ledger.Counters.OtherWriters);
    }

    private static SqliteOwnerCache Cache(SqliteDatabase database) =>
        SqliteResidentConnections.For(database.ConnectionString)!.Ledger.Cache;

    private static async Task CommitAsync(DomainTransactionScope scope, SqliteDatabase database, string statement)
    {
        await using var lease = scope.Begin();
        await database.ExecuteAsync(statement, _ => { }, CancellationToken.None);
        await lease.CommitAsync(CancellationToken.None);
    }

    private static ValueTask<object?> OwnedAsync(SqliteDatabase database, string statement, long id) =>
        database.ReadAsync(statement, SqliteOwner.Character(id), async (command, token) =>
        {
            command.Parameters.AddWithValue("@id", id);
            return await command.ExecuteScalarAsync(token);
        }, CancellationToken.None);

    private void External(string statement)
    {
        using var connection = new SqliteConnection(this.connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = statement;
        command.ExecuteNonQuery();
    }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            try { File.Delete(this.path + suffix); }
            catch (IOException) { }
        }
        return ValueTask.CompletedTask;
    }
}
