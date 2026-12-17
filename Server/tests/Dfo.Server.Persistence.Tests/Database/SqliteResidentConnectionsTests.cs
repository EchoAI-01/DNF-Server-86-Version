using Dfo.Server.Application.Transactions;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;
using Dfo.Server.Testing;

namespace Dfo.Server.Persistence.Tests.Database;

/// <summary>
/// Connections kept between use cases: what they share and what they must not.
/// </summary>
/// <remarks>
/// They share only the connection and the statements compiled on it. Each use case still begins
/// and ends its own transaction, so what one committed is the next one's to read and what one
/// rolled back is nobody's.
/// </remarks>
public sealed class SqliteResidentConnectionsTests : IAsyncDisposable
{
    private const string ReadLevel = "SELECT level FROM characters WHERE character_id=1";
    private readonly string path = Path.Combine(Path.GetTempPath(), $"dfo-resident-{Guid.NewGuid():N}.db");
    private readonly string connectionString;

    public SqliteResidentConnectionsTests()
    {
        this.connectionString = new SqliteConnectionStringBuilder { DataSource = this.path }.ToString();
        CharacterDatabaseSchema.Ensure(this.connectionString);
        using var connection = new SqliteConnection(this.connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO characters(character_id,account_id,name,level) VALUES(1,1,'kept',10)";
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task UseCasesOneAfterAnotherRunTheSameCompiledStatement()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var scope = TestRequired.TransactionScope();
            await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

            var first = await CommandUsedAsync(scope, database);
            var second = await CommandUsedAsync(scope, database);

            Assert.Same(first, second);
        });
    }

    [Fact]
    public async Task ReadsOutsideAnyUseCaseRunTheSameCompiledStatementToo()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var first = await database.ReadAsync(ReadLevel, (command, _) => ValueTask.FromResult(command), CancellationToken.None);
        var second = await database.ReadAsync(ReadLevel, (command, _) => ValueTask.FromResult(command), CancellationToken.None);

        Assert.Same(first, second);
    }

    [Fact]
    public async Task AStatementWhoseTextTheCallerChangedIsNotHandedOutForItsOldText()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var changed = await database.ReadAsync(ReadLevel, (command, _) =>
        {
            command.CommandText = "SELECT 99";
            return ValueTask.FromResult(command);
        }, CancellationToken.None);
        var (next, level) = await database.ReadAsync(ReadLevel, async (command, token) =>
            (command, Convert.ToInt32(await command.ExecuteScalarAsync(token))), CancellationToken.None);

        Assert.NotSame(changed, next);
        Assert.Equal(10, level);
    }

    [Fact]
    public async Task WhatOneUseCaseCommittedTheNextReadsAndWhatOneRolledBackNobodyDoes()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var scope = TestRequired.TransactionScope();
            await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

            await using (var lease = scope.Begin())
            {
                await SetLevelAsync(database, 42);
                await lease.CommitAsync(CancellationToken.None);
            }
            await using (var lease = scope.Begin())
            {
                await SetLevelAsync(database, 7);
                // Left without committing, which rolls it back.
            }

            await using (var lease = scope.Begin())
            {
                Assert.Equal(42L, await LevelAsync(database));
                await lease.CommitAsync(CancellationToken.None);
            }
        });
        // On the executor the use cases commit into the ledger's batch, written out by the time the job ends.
        Assert.Equal(42L, this.ExternalLevel());
    }

    /// <remarks>One compiled statement runs once at a time, so a read nested in its own rows needs another.</remarks>
    [Fact]
    public async Task AStatementReadAgainInsideItsOwnRowsGetsACommandOfItsOwn()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var scope = TestRequired.TransactionScope();
            await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

            await using var lease = scope.Begin();
            var inner = await database.ReadAsync(ReadLevel, async (outer, token) =>
            {
                await using var reader = await outer.ExecuteReaderAsync(token);
                Assert.True(await reader.ReadAsync(token));
                return await database.ReadAsync(ReadLevel, async (nested, innerToken) =>
                {
                    Assert.NotSame(outer, nested);
                    return Convert.ToInt64(await nested.ExecuteScalarAsync(innerToken));
                }, token);
            }, CancellationToken.None);
            await lease.CommitAsync(CancellationToken.None);

            Assert.Equal(10L, inner);
        });
    }

    /// <remarks>
    /// After a settlement that did not go as asked nobody can say what state the connection was
    /// left in, so the next use case is given a fresh one.
    /// </remarks>
    [Fact]
    public async Task AConnectionWhoseSettlementFailedIsNotKept()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var failed = new SqliteDatabaseParticipant(this.connectionString);
        failed.Facet(new object(), _ => new StagedFacet());
        SqliteConnection? before;
        await using (var lease = await failed.LeaseAsync(ReadLevel, CancellationToken.None)) before = lease.Command.Connection;
        // Committed without being prepared: refused, which fails the settlement.
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await failed.CommitAsync(CancellationToken.None));

        var next = new SqliteDatabaseParticipant(this.connectionString);
        SqliteConnection? after;
        await using (var lease = await next.LeaseAsync(ReadLevel, CancellationToken.None)) after = lease.Command.Connection;
        await next.CommitAsync(CancellationToken.None);

        Assert.NotSame(before, after);
    }

    /// <remarks>Its commits still checkpoint, which keeps the log bounded; only less often.</remarks>
    [Fact]
    public async Task AKeptConnectionCheckpointsAtItsOwnThreshold()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var threshold = await database.ReadAsync("PRAGMA wal_autocheckpoint",
            async (command, token) => Convert.ToInt64(await command.ExecuteScalarAsync(token)), CancellationToken.None);

        Assert.Equal(SqliteResidentConnections.CheckpointPages, threshold);
    }

    [Fact]
    public async Task DisposingTheDatabaseLetsGoOfEveryKeptConnection()
    {
        await TestGameplay.RunAsync(async () =>
        {
            var scope = TestRequired.TransactionScope();
            var database = new SqliteDatabase(this.path, scope, keepConnections: true);
            await CommandUsedAsync(scope, database);
            _ = await database.ReadAsync(ReadLevel, (command, _) => ValueTask.FromResult(0), CancellationToken.None);

            await database.DisposeAsync();
            SqliteConnection.ClearAllPools();

            // The log exists exactly as long as some connection is open on the database.
            Assert.False(File.Exists(this.path + "-wal"));
            // And the file can be kept again by whoever opens it next.
            await using var reopened = new SqliteDatabase(this.path, scope, keepConnections: true);
        });
    }

    private static async Task<SqliteCommand> CommandUsedAsync(DomainTransactionScope scope, SqliteDatabase database)
    {
        await using var lease = scope.Begin();
        var used = await database.ReadAsync(ReadLevel, (command, _) => ValueTask.FromResult(command), CancellationToken.None);
        await lease.CommitAsync(CancellationToken.None);
        return used;
    }

    private static ValueTask<int> SetLevelAsync(SqliteDatabase database, int level) =>
        database.ExecuteAsync("UPDATE characters SET level=@level WHERE character_id=1",
            parameters => parameters.AddWithValue("@level", level), CancellationToken.None);

    private static ValueTask<long> LevelAsync(SqliteDatabase database) =>
        database.ReadAsync(ReadLevel, async (command, token) => Convert.ToInt64(await command.ExecuteScalarAsync(token)),
            CancellationToken.None);

    private long ExternalLevel()
    {
        using var connection = new SqliteConnection(this.connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = ReadLevel;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private sealed class StagedFacet : ISqliteStoreFacet
    {
        public bool HasStagedWork => true;
        public ValueTask FlushAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public void Discard() { }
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
