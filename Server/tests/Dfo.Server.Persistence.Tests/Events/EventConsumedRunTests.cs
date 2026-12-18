using Dfo.Server.Abstractions.World;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Events;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Events;

public sealed class EventConsumedRunTests : IDisposable
{
    private readonly string path = Path.Combine(Path.GetTempPath(), $"event-runs-{Guid.NewGuid():N}.db");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReceiptsAreScopedToEventSeasonAndAccountAndRollBackWithTheUseCase(bool keepConnections)
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(path, scope, keepConnections);
        var events = new SqliteEventPersistence(database);
        var run = Guid.NewGuid();
        ValueTask<bool> Record(int id = 220, string season = "first", int account = 1) =>
            events.TryRecordConsumedRunAsync(id, season, new(account), run, default);

        await TestGameplay.RunAsync(async () =>
        {
            await using (var seed = scope.Begin())
            {
                await database.ExecuteAsync("""
                    INSERT INTO event_consumed_runs(event_id,season_id,account_id,run_id)
                    VALUES(220,'previous',1,@run)
                    """, p => p.AddWithValue("@run", run.ToString("N")), default);
                await seed.CommitAsync(default);
            }

            var failure = new InvalidOperationException("Progress save failed.");
            var thrown = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            {
                await using var failed = scope.Begin();
                Assert.True(await Record());
                throw failure;
            });
            Assert.Same(failure, thrown);

            await using (var retry = scope.Begin())
            {
                Assert.True(await Record());
                Assert.False(await Record());
                await retry.CommitAsync(default);
            }

            await using var replay = scope.Begin();
            Assert.False(await Record());
            Assert.False(await Record(season: "previous"));
            Assert.True(await Record(season: "next"));
            Assert.True(await Record(id: 2370));
            Assert.True(await Record(account: 2));
            await replay.CommitAsync(default);
        });
    }

    [Fact]
    public async Task DailyEntryRejectsBothReplaysAndNewRunsOverTheLimitUntilReset()
    {
        var scope = TestRequired.TransactionScope();
        await using var database = new SqliteDatabase(path, scope);
        var entries = new SqliteDailyDungeonEntryLedger(database);
        var day = new DateOnly(2026, 12, 18);
        var run = DungeonRunId.New();
        await TestGameplay.RunAsync(async () =>
        {
            await using var lease = scope.Begin();
            Assert.True(await entries.TryConsumeAsync(6001, new(1), day, run, 2, default));
            Assert.False(await entries.TryConsumeAsync(6001, new(1), day, run, 2, default));
            Assert.True(await entries.TryConsumeAsync(6001, new(1), day, DungeonRunId.New(), 2, default));
            Assert.False(await entries.TryConsumeAsync(6001, new(1), day, DungeonRunId.New(), 2, default));
            Assert.True(await entries.TryConsumeAsync(6001, new(1), day.AddDays(1), DungeonRunId.New(), 2, default));
            await lease.CommitAsync(default);
        });
    }

    public void Dispose()
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
        SqliteConnection.ClearPool(connection);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            File.Delete(path + suffix);
    }
}
