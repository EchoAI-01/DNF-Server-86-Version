using System.Buffers.Binary;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Inventory;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Inventory;

/// <summary>
/// Fault-injection and orphan-detection coverage for <c>item_slots</c> / <c>items</c> integrity (Issue #8).
/// </summary>
public sealed class ItemSlotIntegrityTests
{
    private static readonly ContainerId Main = ContainerId.ForCharacter(new CharacterId(1), InventoryContainerType.Main);
    private const int TutorialPotionId = 8474;

    [Theory]
    [InlineData("move")]
    [InlineData("split")]
    [InlineData("merge")]
    [InlineData("delete")]
    [InlineData("tutorial-grant")]
    public async Task Injected_sql_failure_rolls_back_without_creating_orphan_slots(string scenario)
    {
        await using var env = await IsolatedEnv.CreateAsync();
        await env.SeedPotionAsync(slot: 65, count: 5);
        if (scenario == "merge") await env.SeedPotionAsync(slot: 3, count: 2);

        var triggerSql = scenario switch
        {
            "move" => "CREATE TRIGGER fault_move BEFORE INSERT ON item_slots WHEN NEW.slot_index=3 BEGIN SELECT RAISE(ABORT,'injected move insert failure'); END;",
            "split" => "CREATE TRIGGER fault_split BEFORE INSERT ON item_slots WHEN NEW.slot_index=3 BEGIN SELECT RAISE(ABORT,'injected split insert failure'); END;",
            "merge" => "CREATE TRIGGER fault_merge BEFORE DELETE ON items BEGIN SELECT RAISE(ABORT,'injected merge delete failure'); END;",
            "delete" => "CREATE TRIGGER fault_delete BEFORE DELETE ON items BEGIN SELECT RAISE(ABORT,'injected consume delete failure'); END;",
            "tutorial-grant" => "CREATE TRIGGER fault_grant BEFORE INSERT ON item_slots WHEN NEW.slot_index=3 BEGIN SELECT RAISE(ABORT,'injected grant insert failure'); END;",
            _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
        };
        await env.ExecuteAsync(triggerSql);

        var beforeSnapshot = await env.DumpInventoryAsync();

        var ex = await Assert.ThrowsAsync<SqliteException>(() => env.InTransactionAsync(async session =>
        {
            switch (scenario)
            {
                case "move":
                    await session.PutAsync(Main, 3, await session.TakeAsync((await session.GetAsync(Main, 65, default))!, null, default), default);
                    break;
                case "split":
                    await session.PutAsync(Main, 3, await session.TakeAsync((await session.GetAsync(Main, 65, default))!, 2, default), default);
                    break;
                case "merge":
                    await session.PutAsync(Main, 3, await session.TakeAsync((await session.GetAsync(Main, 65, default))!, null, default), default);
                    break;
                case "delete":
                    await session.DeleteItemAsync(await session.TakeAsync((await session.GetAsync(Main, 65, default))!, null, default), default);
                    break;
                case "tutorial-grant":
                    await session.PutAsync(Main, 3, await session.CreateAsync(TutorialPotion(1), default), default);
                    break;
            }
        }));
        Assert.Equal(19, ex.SqliteErrorCode);
        Assert.Equal(0L, await env.OrphanCountAsync());
        Assert.Equal(beforeSnapshot, await env.DumpInventoryAsync());
    }

    [Fact]
    public async Task Swallowed_mutation_fault_still_prevents_commit_and_leaves_zero_orphans()
    {
        await using var env = await IsolatedEnv.CreateAsync();
        await env.SeedPotionAsync(slot: 65, count: 5);
        await env.ExecuteAsync("CREATE TRIGGER fault_put BEFORE INSERT ON item_slots WHEN NEW.slot_index=3 BEGIN SELECT RAISE(ABORT,'injected put failure'); END;");
        var before = await env.DumpInventoryAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => env.InTransactionAsync(async session =>
        {
            var moved = await session.TakeAsync((await session.GetAsync(Main, 65, default))!, null, default);
            await Assert.ThrowsAsync<SqliteException>(() => session.PutAsync(Main, 3, moved, default).AsTask());
            // Caller swallows the exception and tries to continue/commit; faulted session must refuse commit.
        }));

        Assert.Equal(0L, await env.OrphanCountAsync());
        Assert.Equal(before, await env.DumpInventoryAsync());
    }

    [Fact]
    public async Task Deferred_commit_failure_after_tutorial_potion_move_rolls_back_both_tables()
    {
        await using var env = await IsolatedEnv.CreateAsync();
        await env.SeedPotionAsync(slot: 65, count: 1);
        await env.ExecuteAsync("""
            CREATE TABLE commit_parent(id INTEGER PRIMARY KEY);
            CREATE TABLE commit_child(id INTEGER REFERENCES commit_parent(id) DEFERRABLE INITIALLY DEFERRED);
            CREATE TRIGGER fault_commit AFTER INSERT ON item_slots WHEN NEW.slot_index=3
            BEGIN INSERT INTO commit_child VALUES(404); END;
            """);
        var before = await env.DumpInventoryAsync();

        var ex = await Assert.ThrowsAsync<SqliteException>(() => env.InTransactionAsync(async session =>
        {
            var taken = await session.TakeAsync((await session.GetAsync(Main, 65, default))!, null, default);
            await session.PutAsync(Main, 3, taken, default);
        }));
        Assert.Equal(19, ex.SqliteErrorCode);
        Assert.Equal(787, ex.SqliteExtendedErrorCode);
        Assert.Equal(0L, await env.OrphanCountAsync());
        Assert.Equal(before, await env.DumpInventoryAsync());
    }

    [Fact]
    public async Task Tampered_orphan_slot_is_refused_explicitly_by_store_and_entry_tables()
    {
        await using var env = await IsolatedEnv.CreateAsync();
        // Simulate external tampering with foreign_keys disabled (the historical Issue #8 shape).
        await env.ExecuteWithoutForeignKeysAsync("""
            INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count)
            VALUES('character',1,0,3,'template',8474,8474,1);
            INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count)
            VALUES('character',1,3,12,'world',9001,9001,1);
            INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count)
            VALUES('account',1,12,0,'template',8474,9002,1);
            INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count)
            VALUES('character',1,19,0,'world',9003,9003,1);
            """);

        var getError = await Assert.ThrowsAsync<InvalidDataException>(() => env.InTransactionAsync(async session =>
            _ = await session.GetAsync(Main, 3, default)));
        Assert.Contains("8474", getError.Message, StringComparison.Ordinal);

        var getAllError = await Assert.ThrowsAsync<InvalidDataException>(() => env.InTransactionAsync(async session =>
            _ = await session.GetAllAsync(Main, default)));
        Assert.Contains("8474", getAllError.Message, StringComparison.Ordinal);

        var db = new SqliteDatabase(env.Path, TestRequired.TransactionScope());
        var charTable = new SqliteCharacterItemTable(db);
        var charErr = await Assert.ThrowsAsync<InvalidDataException>(() => charTable.ReadByCharacterAsync(new CharacterId(1), default).AsTask());
        Assert.Contains("8474", charErr.Message, StringComparison.Ordinal);

        var wornErr = await Assert.ThrowsAsync<InvalidDataException>(() => charTable.ReadWornByAccountAsync(new AccountId(1), default).AsTask());
        Assert.Contains("9001", wornErr.Message, StringComparison.Ordinal);

        var cargoTable = new SqliteAccountCargoItemTable(db);
        var cargoErr = await Assert.ThrowsAsync<InvalidDataException>(() => cargoTable.ReadByAccountAsync(new AccountId(1), default).AsTask());
        Assert.Contains("9002", cargoErr.Message, StringComparison.Ordinal);

        var titleTable = new SqliteCharacterTitleBookTable(db);
        var titleErr = await Assert.ThrowsAsync<InvalidDataException>(() => titleTable.ReadAsync(new CharacterId(1), default).AsTask());
        Assert.Contains("9003", titleErr.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ledger_batch_isolates_foreign_key_violation_to_its_savepoint_and_preserves_batch_health()
    {
        await using var env = await IsolatedEnv.CreateAsync();
        await env.SeedPotionAsync(slot: 65, count: 5);
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(env.Path, scope, keepConnections: true);
        var store = new SqliteItemDomainStore(env.Path, TestRequired.NoContentsEvents);

        await TestGameplay.RunAsync(async () =>
        {
            // Use case 1 commits inside the ledger batch: move slot 65 -> slot 66.
            await using (var tx1 = scope.Begin())
            {
                var session = store.SessionIn(scope.Current!);
                var taken = await session.TakeAsync((await session.GetAsync(Main, 65, default))!, null, default);
                await session.PutAsync(Main, 66, taken, default);
                await tx1.CommitAsync(default);
            }

            // Use case 2 violates item_slots FK (orphan insert) inside its savepoint and rolls back cleanly.
            await using (var tx2 = scope.Begin())
            {
                var refusal = await Assert.ThrowsAsync<SqliteException>(() => database.ExecuteAsync(
                    "INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count) "
                    + "VALUES('character',1,0,3,'template',8474,8474,1)",
                    _ => { }, default).AsTask());
                Assert.Equal(19, refusal.SqliteErrorCode);
                Assert.Equal(787, refusal.SqliteExtendedErrorCode);
                // Leaving without CommitAsync rolls back this savepoint only.
            }

            // Use case 3 violates parent delete FK inside its savepoint and rolls back cleanly.
            await using (var tx3 = scope.Begin())
            {
                var refusal = await Assert.ThrowsAsync<SqliteException>(() => database.ExecuteAsync(
                    "DELETE FROM items WHERE item_uid IN (SELECT core_uid FROM item_slots WHERE owner_scope='character' AND owner_id=1 AND list_type=0 AND slot_index=66)",
                    _ => { }, default).AsTask());
                Assert.Equal(19, refusal.SqliteErrorCode);
                Assert.Equal(787, refusal.SqliteExtendedErrorCode);
                // Leaving without CommitAsync rolls back this savepoint only.
            }

            // Use case 4 commits in the same batch after the rolled-back savepoints: move slot 66 -> slot 3.
            await using (var tx4 = scope.Begin())
            {
                var session = store.SessionIn(scope.Current!);
                var held = await session.GetAsync(Main, 66, default);
                Assert.NotNull(held);
                var taken = await session.TakeAsync(held, null, default);
                await session.PutAsync(Main, 3, taken, default);
                await tx4.CommitAsync(default);
            }

            // Owner cache serves repeated slot reads consistently after batch writes/rollbacks.
            var cache = SqliteResidentConnections.For(database.ConnectionString)!.Ledger.Cache;
            var hitsBefore = cache.Hits;
            await using (var readTx = scope.Begin(readOnly: true))
            {
                var session = store.SessionIn(scope.Current!);
                Assert.Equal(5, (await session.GetAsync(Main, 3, default))!.Count);
                Assert.Equal(5, (await session.GetAsync(Main, 3, default))!.Count);
                Assert.Null(await session.GetAsync(Main, 66, default));
            }
            Assert.True(cache.Hits > hitsBefore);
        });

        Assert.Equal(0L, await env.OrphanCountAsync());
        var finalState = await env.DumpInventoryAsync();
        Assert.Contains("slot:character:1:0:3:template:8474:", finalState, StringComparison.Ordinal);
        Assert.DoesNotContain("slot:character:1:0:65:", finalState, StringComparison.Ordinal);
        Assert.DoesNotContain("slot:character:1:0:66:", finalState, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ledger_owner_cache_does_not_cache_tampered_orphan_slot_and_refuses_read()
    {
        await using var env = await IsolatedEnv.CreateAsync();
        await env.ExecuteWithoutForeignKeysAsync("""
            INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count)
            VALUES('character',1,0,3,'template',8474,8474,1);
            """);
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(env.Path, scope, keepConnections: true);
        var store = new SqliteItemDomainStore(env.Path, TestRequired.NoContentsEvents);

        await TestGameplay.RunAsync(async () =>
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                await using var tx = scope.Begin(readOnly: true);
                var session = store.SessionIn(scope.Current!);
                var singleError = await Assert.ThrowsAsync<InvalidDataException>(() => session.GetAsync(Main, 3, default).AsTask());
                Assert.Contains("8474", singleError.Message, StringComparison.Ordinal);
                var allError = await Assert.ThrowsAsync<InvalidDataException>(() => session.GetAllAsync(Main, default).AsTask());
                Assert.Contains("8474", allError.Message, StringComparison.Ordinal);
            }
        });
    }

    private static ItemSnapshot TutorialPotion(int count) => new()
    {
        ItemId = TutorialPotionId,
        LegacyKind = 2,
        Type = ItemTraits.Consumable,
        IsPile = true,
        Count = count,
    };

    private sealed class IsolatedEnv : IAsyncDisposable
    {
        public string Path { get; }
        public SqliteItemDomainStore Store { get; }

        private IsolatedEnv(string path, SqliteItemDomainStore store)
        {
            Path = path;
            Store = store;
        }

        public static async Task<IsolatedEnv> CreateAsync()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"dfo-slot-integrity-{Guid.NewGuid():N}.db");
            _ = new SqliteDatabase(path, TestRequired.TransactionScope());
            var env = new IsolatedEnv(path, new SqliteItemDomainStore(path, TestRequired.NoContentsEvents));
            await env.ExecuteAsync("""
                INSERT INTO accounts(account_id,m_id) VALUES(1,'slot-integrity');
                INSERT INTO characters(character_id,account_id,name) VALUES(1,1,'tester');
                """);
            return env;
        }

        public async Task SeedPotionAsync(int slot, int count)
        {
            var core = new byte[82];
            core[0] = 2;
            BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(1, 4), TutorialPotionId);
            BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(5, 4), count);
            BinaryPrimitives.WriteInt32LittleEndian(core.AsSpan(21, 4), -1);
            core[66] = byte.MaxValue;
            await using var conn = Open();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO items(item_core) VALUES(@core);
                INSERT INTO item_slots(owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count)
                VALUES('character',1,0,@slot,'template',@itemId,last_insert_rowid(),@count);
                """;
            cmd.Parameters.AddWithValue("@core", core);
            cmd.Parameters.AddWithValue("@slot", slot);
            cmd.Parameters.AddWithValue("@itemId", TutorialPotionId);
            cmd.Parameters.AddWithValue("@count", count);
            await cmd.ExecuteNonQueryAsync();
        }

        public Task InTransactionAsync(Func<IItemDomainStoreSession, ValueTask> action) =>
            TestGameplay.RunAsync(async () =>
            {
                var scope = TestRequired.TransactionScope();
                await using var tx = scope.Begin();
                await action(Store.SessionIn(scope.Current!));
                await tx.CommitAsync(default);
            });

        public async Task ExecuteAsync(string sql)
        {
            await using var conn = Open();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task ExecuteWithoutForeignKeysAsync(string sql)
        {
            await using var conn = new SqliteConnection(
                new SqliteConnectionStringBuilder { DataSource = Path, ForeignKeys = false }.ToString());
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<long> OrphanCountAsync()
        {
            await using var conn = Open();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM item_slots s LEFT JOIN items i ON i.item_uid = s.core_uid WHERE i.item_uid IS NULL";
            return Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        public async Task<string> DumpInventoryAsync()
        {
            await using var conn = Open();
            var lines = new List<string>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT item_uid,hex(item_core) FROM items ORDER BY item_uid";
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    lines.Add($"item:{reader.GetInt64(0)}:{reader.GetString(1)}");
            }
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT owner_scope,owner_id,list_type,slot_index,kind,id,core_uid,count FROM item_slots ORDER BY owner_scope,owner_id,list_type,slot_index";
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    lines.Add($"slot:{reader.GetString(0)}:{reader.GetInt64(1)}:{reader.GetInt32(2)}:{reader.GetInt32(3)}:{reader.GetString(4)}:{reader.GetInt64(5)}:{reader.GetInt64(6)}:{reader.GetInt32(7)}");
            }
            return string.Join('\n', lines);
        }

        private SqliteConnection Open()
        {
            var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path }.ToString());
            conn.Open();
            return conn;
        }

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(Path); } catch (IOException) { }
            return ValueTask.CompletedTask;
        }
    }
}
