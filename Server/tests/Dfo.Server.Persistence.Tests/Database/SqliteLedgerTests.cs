using Dfo.Server.Application.Transactions;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Schema;
using Microsoft.Data.Sqlite;
using Dfo.Server.Testing;

namespace Dfo.Server.Persistence.Tests.Database;

/// <summary>
/// The executor's use cases committing a batch at a time: what other connections see, and when.
/// </summary>
/// <remarks>
/// A job holds the ledger until it ends, so inside a job nothing it committed has been written out
/// unless a use case asked for durability; a job that ends with nothing queued behind it writes the
/// batch out before its caller resumes.
/// </remarks>
public sealed class SqliteLedgerTests : IAsyncDisposable
{
    private const string ReadLevel = "SELECT level FROM characters WHERE character_id=1";
    private const string ReadName = "SELECT name FROM characters WHERE character_id=1";
    private readonly string path = Path.Combine(Path.GetTempPath(), $"dfo-ledger-{Guid.NewGuid():N}.db");
    private readonly string connectionString;

    public SqliteLedgerTests()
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
    public async Task AUseCaseCommittedOnTheExecutorReachesOtherConnectionsWhenItsJobEnds()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            Assert.Equal(10L, this.External(ReadLevel));
        });

        Assert.Equal(42L, this.External(ReadLevel));
    }

    [Fact]
    public async Task AUseCaseRolledBackTakesOnlyItsOwnWritesOutOfTheBatch()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var seen = await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            await using (var lease = scope.Begin())
            {
                await SetLevelAsync(database, 7);
                // Left without committing, which rolls it back.
            }
            await using (var lease = scope.Begin())
            {
                var level = await LevelAsync(database);
                await lease.CommitAsync(CancellationToken.None);
                return level;
            }
        });

        Assert.Equal(42L, seen);
        Assert.Equal(42L, this.External(ReadLevel));
    }

    /// <remarks>Everything before it is in the same batch, so it never reaches the disk alone.</remarks>
    [Fact]
    public async Task AUseCaseThatRequiresDurabilityIsWrittenOutWithEverythingBeforeItBeforeItSettles()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            await using (var lease = scope.Begin())
            {
                await database.ExecuteAsync("UPDATE characters SET name='durable' WHERE character_id=1",
                    _ => { }, CancellationToken.None);
                scope.Current!.RequireDurable();
                await lease.CommitAsync(CancellationToken.None);
            }

            Assert.Equal("durable", this.External(ReadName));
            Assert.Equal(42L, this.External(ReadLevel));
            // Committed is not yet on the disk; the log is synced before the use case replies.
            var counters = SqliteResidentConnections.For(database.ConnectionString)!.Ledger.Counters;
            Assert.Equal(1L, counters.DurableCommits);
            Assert.True(counters.Syncs >= 1);
        });
    }

    [Fact]
    public async Task AReadOnlyUseCaseCannotWriteThroughTheLedgerAndTheNextUseCaseCan()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        await TestGameplay.RunAsync(async () =>
        {
            await using (var lease = scope.Begin(readOnly: true))
            {
                var transaction = scope.Current!;
                var participant = transaction.Enlist(database.ConnectionString,
                    () => new SqliteDatabaseParticipant(database.ConnectionString, readOnly: true, transaction));
                await using var command = await participant.CommandAsync(CancellationToken.None);
                command.CommandText = "UPDATE characters SET level=99 WHERE character_id=1";
                var refused = await Assert.ThrowsAsync<SqliteException>(() => command.ExecuteNonQueryAsync());
                Assert.Equal(SQLitePCL.raw.SQLITE_READONLY, refused.SqliteErrorCode);
            }

            await CommitLevelAsync(scope, database, 42);
        });

        Assert.Equal(42L, this.External(ReadLevel));
    }

    [Fact]
    public async Task AReadOutsideAnyUseCaseOnTheExecutorSeesWhatTheBatchHolds()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var seen = await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            return await LevelAsync(database);
        });

        Assert.Equal(42L, seen);
    }

    [Fact]
    public async Task WaitingForWhatWasCommittedEndsWhenTheBatchIsWrittenOut()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var pending = await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            var waiting = database.WaitCommittedAsync(CancellationToken.None).AsTask();
            Assert.False(waiting.IsCompleted);
            return waiting;
        });

        await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(42L, this.External(ReadLevel));
    }

    [Fact]
    public async Task NothingIsAwaitedWhenNoBatchIsOpen()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        Assert.True(database.WaitCommittedAsync(CancellationToken.None).IsCompleted);
    }

    /// <remarks>
    /// A connection closed mid-transaction would have rolled it back; the ledger does the same, and
    /// fails the job, rather than commit half a use case with the batch or hold the ledger forever.
    /// </remarks>
    [Fact]
    public async Task AUseCaseStillOpenWhenItsJobEndsIsRolledBackAndTheLedgerIsFreeAgain()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        var failure = await Record.ExceptionAsync(() => TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            _ = scope.Begin();
            await SetLevelAsync(database, 7);
        }));

        Assert.NotNull(failure);
        Assert.Equal(42L, this.External(ReadLevel));
        await TestGameplay.RunAsync(() => CommitLevelAsync(scope, database, 43));
        Assert.Equal(43L, this.External(ReadLevel));
    }

    [Fact]
    public async Task DisposingTheDatabaseWritesOutTheOpenBatch()
    {
        var scope = TestRequired.TransactionScope();
        var database = new SqliteDatabase(this.path, scope, keepConnections: true);

        await TestGameplay.RunAsync(async () =>
        {
            await CommitLevelAsync(scope, database, 42);
            await database.DisposeAsync();
        });

        Assert.Equal(42L, this.External(ReadLevel));
    }

    private static async Task CommitLevelAsync(DomainTransactionScope scope, SqliteDatabase database, int level)
    {
        await using var lease = scope.Begin();
        await SetLevelAsync(database, level);
        await lease.CommitAsync(CancellationToken.None);
    }

    private static ValueTask<int> SetLevelAsync(SqliteDatabase database, int level) =>
        database.ExecuteAsync("UPDATE characters SET level=@level WHERE character_id=1",
            parameters => parameters.AddWithValue("@level", level), CancellationToken.None);

    private static ValueTask<long> LevelAsync(SqliteDatabase database) =>
        database.ReadAsync(ReadLevel, async (command, token) => Convert.ToInt64(await command.ExecuteScalarAsync(token)),
            CancellationToken.None);

    private object? External(string statement)
    {
        using var connection = new SqliteConnection(this.connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = statement;
        return command.ExecuteScalar();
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
