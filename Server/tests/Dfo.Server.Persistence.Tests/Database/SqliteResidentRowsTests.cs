using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Persistence.Characters;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;
using Dfo.Server.Testing;

namespace Dfo.Server.Persistence.Tests.Database;

/// <summary>
/// A character's row kept resident on the executor: read once per change into the same object, and
/// read again whenever it may have changed, however it changed.
/// </summary>
public sealed class SqliteResidentRowsTests : IAsyncDisposable
{
    private static readonly CharacterId First = new(1);
    private static readonly CharacterId Second = new(2);
    private readonly string path = Path.Combine(Path.GetTempPath(), $"dfo-resident-rows-{Guid.NewGuid():N}.db");
    private readonly string connectionString;

    public SqliteResidentRowsTests()
    {
        this.connectionString = new SqliteConnectionStringBuilder { DataSource = this.path }.ToString();
        CharacterDatabaseSchema.Ensure(this.connectionString);
        this.External("""
            INSERT INTO characters(character_id,account_id,name,level,exp,bonus_sp)
            VALUES(1,7,'first',10,100,3),(2,8,'second',20,200,4);
            """);
    }

    [Fact]
    public async Task ARowIsReadOnceAndUsedAgainByEveryReadOfItInLaterJobs()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        var table = new SqliteCharacterTable(database, TimeProvider.System);
        var entry = new SqliteCharacterEntryTable(database);

        var progress = await TestGameplay.RunAsync(() => table.FindProgressAsync(First, default).AsTask());
        var (owner, bonus) = await TestGameplay.RunAsync(async () =>
            (await table.FindOwnerAsync(First, default), await entry.FindBonusPointsAsync(First, default)));

        Assert.Equal(new CharacterProgressRow(10, 100), progress);
        Assert.Equal(7, owner!.Value.Value);
        Assert.Equal(3, bonus!.BonusSp);
        Assert.Equal(1L, Cache(database).ResidentReads);
        Assert.Equal(2L, Cache(database).ResidentHits);
    }

    [Fact]
    public async Task AWriteIsReadAtOnceAndAnotherCharactersLeavesTheRowAsKept()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        var table = new SqliteCharacterTable(database, TimeProvider.System);

        var (changed, untouched) = await TestGameplay.RunAsync(async () =>
        {
            await table.FindProgressAsync(First, default);
            await table.FindProgressAsync(Second, default);
            await CommitAsync(scope, database, "UPDATE characters SET level=42 WHERE character_id=1");
            return (await table.FindProgressAsync(First, default), await table.FindProgressAsync(Second, default));
        });

        Assert.Equal(42, changed!.Level);
        Assert.Equal(20, untouched!.Level);
        Assert.Equal(3L, Cache(database).ResidentReads);
    }

    /// <remarks>Moving through a town rewrites the row without touching anything built from it.</remarks>
    [Fact]
    public async Task AnAnswerIsBuiltAgainOnlyWhenItsOwnColumnsChanged()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        var table = new SqliteCharacterTable(database, TimeProvider.System);
        var entry = new SqliteCharacterEntryTable(database);

        var (progress, moved, bonus, rewarded) = await TestGameplay.RunAsync(async () =>
        {
            var progress = await table.FindProgressAsync(First, default);
            var bonus = await entry.FindBonusPointsAsync(First, default);
            await CommitAsync(scope, database, "UPDATE characters SET pos_x=99, bonus_sp=5 WHERE character_id=1");
            return (progress, await table.FindProgressAsync(First, default),
                bonus, await entry.FindBonusPointsAsync(First, default));
        });

        Assert.Same(progress, moved);
        Assert.NotSame(bonus, rewarded);
        Assert.Equal(5, rewarded!.BonusSp);
        Assert.Equal(2L, Cache(database).ResidentReads);
    }

    /// <remarks>The read in between saw the write the use case then took back.</remarks>
    [Fact]
    public async Task WhatAUseCaseRolledBackIsNotAnsweredAfterwards()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        var table = new SqliteCharacterTable(database, TimeProvider.System);

        var (during, after) = await TestGameplay.RunAsync(async () =>
        {
            await table.FindProgressAsync(First, default);
            CharacterProgressRow? during;
            await using (var lease = scope.Begin())
            {
                await database.ExecuteAsync("UPDATE characters SET level=7 WHERE character_id=1", _ => { },
                    CancellationToken.None);
                during = await table.FindProgressAsync(First, default);
                // Left without committing, which rolls it back.
            }
            return (during, await table.FindProgressAsync(First, default));
        });

        Assert.Equal(7, during!.Level);
        Assert.Equal(10, after!.Level);
    }

    /// <remarks>
    /// The first row's change was reported before the statement failed on the second and took the
    /// first back, and the use case went on to commit: what the row holds comes from reading it.
    /// </remarks>
    [Fact]
    public async Task AStatementThatFailedAfterItsTriggersRanLeavesTheRowAsItIs()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        var table = new SqliteCharacterTable(database, TimeProvider.System);

        var after = await TestGameplay.RunAsync(async () =>
        {
            await table.FindStandingAsync(First, default);
            await using (var lease = scope.Begin())
            {
                await Assert.ThrowsAsync<SqliteException>(async () => await database.ExecuteAsync(
                    "UPDATE characters SET highest_level=CASE character_id WHEN 1 THEN 50 ELSE 0 END",
                    _ => { }, CancellationToken.None));
                await lease.CommitAsync(CancellationToken.None);
            }
            return await table.FindStandingAsync(First, default);
        });

        Assert.Equal(10, after!.CareerChange.HighestLevel);
        // Read again: the trigger did report the change the failed statement took back.
        Assert.Equal(2L, Cache(database).ResidentReads);
    }

    [Fact]
    public async Task ADeletedCharacterAnswersOnlyWhereItsStatementDid()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        var table = new SqliteCharacterTable(database, TimeProvider.System);

        var (owner, progress, goneOwner, goneProgress) = await TestGameplay.RunAsync(async () =>
        {
            await table.FindOwnerAsync(First, default);
            await CommitAsync(scope, database, "UPDATE characters SET delete_flag=1 WHERE character_id=1");
            var owner = await table.FindOwnerAsync(First, default);
            var progress = await table.FindProgressAsync(First, default);
            await CommitAsync(scope, database, "DELETE FROM characters WHERE character_id=1");
            return (owner, progress, await table.FindOwnerAsync(First, default),
                await table.FindProgressAsync(First, default));
        });

        Assert.Null(owner);
        Assert.Equal(10, progress!.Level);
        Assert.Null(goneOwner);
        Assert.Null(goneProgress);
    }

    /// <remarks>Only the ledger's own connection reports what it changes; another can commit only
    /// between batches.</remarks>
    [Fact]
    public async Task WhatAnotherConnectionCommittedIsReadByTheNextBatch()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        var table = new SqliteCharacterTable(database, TimeProvider.System);

        await TestGameplay.RunAsync(() => table.FindProgressAsync(First, default).AsTask());
        this.External("UPDATE characters SET level=43 WHERE character_id=1");
        var seen = await TestGameplay.RunAsync(() => table.FindProgressAsync(First, default).AsTask());

        Assert.Equal(43, seen!.Level);
    }

    [Fact]
    public async Task OffTheExecutorTheRowIsReadForTheCallAlone()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        var builds = new SqliteCharacterSkillBuildTable(database);
        this.External("UPDATE characters SET active_skill_build=1 WHERE character_id=2");

        var state = await builds.ReadAsync(Second, default);

        Assert.Equal(1, state.Active.Value);
        Assert.Equal(0L, Cache(database).ResidentReads);
    }

    /// <remarks>What is built from an owner's rows can be kept while its mark stands still.</remarks>
    [Fact]
    public async Task AnOwnersMarkMovesWithAnyChangeToItsRowsAndWithNothingElse()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);
        var changes = new SqliteStoredOwnerChanges(database);
        long Mark() => changes.StampOf(First, new AccountId(7)) ?? throw new InvalidOperationException("No mark on the executor.");

        var (start, still, otherCharacter, ownStats, ownAccount, during, rolledBack) = await TestGameplay.RunAsync(async () =>
        {
            var start = Mark();
            var still = Mark();
            await CommitAsync(scope, database, "UPDATE characters SET level=11 WHERE character_id=2");
            var otherCharacter = Mark();
            await CommitAsync(scope, database, "INSERT INTO character_stats(character_id,carried_gold) VALUES(1,5)");
            var ownStats = Mark();
            await CommitAsync(scope, database, "INSERT INTO accounts(account_id,m_id) VALUES(7,'first')");
            var ownAccount = Mark();
            long during;
            await using (var lease = scope.Begin())
            {
                await database.ExecuteAsync("UPDATE characters SET level=12 WHERE character_id=1", _ => { },
                    CancellationToken.None);
                during = Mark();
                // Left without committing, which rolls it back.
            }
            return (start, still, otherCharacter, ownStats, ownAccount, during, Mark());
        });
        this.External("UPDATE characters SET level=13 WHERE character_id=2");
        var afterAnotherWriter = await TestGameplay.RunAsync(() => Task.FromResult(Mark()));

        Assert.Equal(start, still);
        Assert.Equal(start, otherCharacter);
        Assert.True(ownStats > otherCharacter);
        Assert.True(ownAccount > ownStats);
        Assert.True(during > ownAccount);
        Assert.True(rolledBack > during);
        // Another connection's change is not heard of row by row, so every mark moves past it.
        Assert.True(afterAnotherWriter > rolledBack);
        Assert.Null(changes.StampOf(First, new AccountId(7)));
    }

    private static SqliteOwnerCache Cache(SqliteDatabase database) =>
        SqliteResidentConnections.For(database.ConnectionString)!.Ledger.Cache;

    private static async Task CommitAsync(DomainTransactionScope scope, SqliteDatabase database, string statement)
    {
        await using var lease = scope.Begin();
        await database.ExecuteAsync(statement, _ => { }, CancellationToken.None);
        await lease.CommitAsync(CancellationToken.None);
    }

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
