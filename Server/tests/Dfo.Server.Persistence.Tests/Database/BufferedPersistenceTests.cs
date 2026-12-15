using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.World;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Characters;
using Dfo.Server.Persistence.Characters;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.DomainEvents;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Tests.Database;

public sealed class BufferedPersistenceTests
{
    private static readonly CharacterId Who = new(1);
    private static readonly CharacterId Other = new(2);

    private static readonly KillSnapshot Snapshot = new(
        SelectedSessionIdentity.Create(new(1), Who, new("repeat"), 1, 10011),
        DungeonRunId.New(), 1, new(123, 5, MonsterRank.Ordinary, true),
        new(new(Base: 5), 1, 5, false), new(10, 10, 0, 0), 0);

    [Fact]
    public Task RepeatedKillCommitsWithoutOpeningSqliteOrWaitingForTheWriter() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms: true, memory: true);
        await f.Kill(5, snapshot: Snapshot);
        foreach (var commit in new[] { false, true })
        {
            await using var tx = f.Scope.Begin();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await f.Buffer.Writer!.WaitAsync(deadline.Token);
            try
            {
                await f.Buffer.BeginAsync(WriteIntent.MonsterKill, [Who], deadline.Token);
                Assert.Equal(Snapshot, f.Buffer.Previous);
                Assert.True(f.Buffer.TryRepeat(Snapshot, Snapshot.Award with { Total = 10 }));
                if (commit) await tx.CommitAsync(deadline.Token);
            }
            finally { f.Buffer.Writer.Release(); }
            if (!commit) await tx.DisposeAsync();
            Assert.Equal(commit ? 10 : 5, (await f.Characters.FindProgressAsync(Who, default))!.Experience);
        }
        await f.Buffer.FlushRoomsAsync(default);
        Assert.Equal(10, f.Stored);
        Assert.Equal(2, f.Events);
        Assert.Equal(2, f.Count("SELECT count(distinct batch_id) FROM domain_events"));
    });

    [Fact]
    public Task BackgroundFlushSkipsTheClaimedBatchAndPartyFlushCannotWriteItsOldVersion() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms: true, memory: true);
        await f.Kill(5, snapshot: Snapshot);
        await using (var tx = f.Scope.Begin())
        {
            await f.Buffer.BeginAsync(WriteIntent.MonsterKill, [Who], default);
            Assert.True(f.Buffer.TryRepeat(Snapshot, Snapshot.Award with { Total = 10 }));
            await f.Buffer.FlushRoomsAsync(default);
            Assert.Equal(0, f.Events);
            await Assert.ThrowsAsync<InvalidOperationException>(() => f.Buffer.FlushPartyAsync([Who], default).AsTask());
            await tx.CommitAsync(default);
        }
        await f.Buffer.FlushPartyAsync([Who], default);
        Assert.Equal(2, f.Events);
        Assert.Equal(10, f.Stored);
    });

    [Fact]
    public Task CrossOwnerChangeInvalidatesPreviousEligibility() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms: true, memory: true);
        await f.Kill(5, snapshot: Snapshot);
        await using (var tx = f.Scope.Begin())
        {
            await f.Buffer.BeginAsync(WriteIntent.Durable, [Other], default);
            await f.Db.ExecuteAsync("INSERT INTO account_premiums(account_id,premium_type) VALUES(1,8)", _ => { }, default);
            await tx.CommitAsync(default);
        }
        await using var next = f.Scope.Begin();
        await f.Buffer.BeginAsync(WriteIntent.MonsterKill, [Who], default);
        Assert.Null(f.Buffer.Previous);
    });

    [Fact]
    public Task ExpiryLevelUpAndOverflowNeverReuseThePreviousReward() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms: true, memory: true);
        await f.Kill(5, snapshot: Snapshot);
        await using var tx = f.Scope.Begin();
        await f.Buffer.BeginAsync(WriteIntent.MonsterKill, [Who], default);
        var award = Snapshot.Award with { Total = 10 };
        Assert.False(f.Buffer.TryRepeat(Snapshot, award with { Level = 2, LeveledUp = true }));
        Assert.False(f.Buffer.TryRepeat(Snapshot, award with { Overflow = 1 }));
        f.Clock.Now += TimeSpan.FromSeconds(1);
        Assert.False(f.Buffer.TryRepeat(Snapshot, award));
        await tx.CommitAsync(default);
        await f.Buffer.DrainAfterStopAsync(default);
        Assert.Equal(5, f.Stored);
        Assert.Equal(1, f.Events);
    });

    [Theory]
    [InlineData("INSERT INTO character_active_quests VALUES(1,1,7,3)")]
    [InlineData("INSERT INTO account_premiums(account_id,premium_type) VALUES(1,8)")]
    public Task RelatedStatePreventsRepeat(string sql) => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms: true, memory: true);
        f.Sql(sql);
        await f.Kill(5, snapshot: Snapshot);
        await using var tx = f.Scope.Begin();
        await f.Buffer.BeginAsync(WriteIntent.MonsterKill, [Who], default);
        Assert.Null(f.Buffer.Previous);
    });

    [Fact]
    public Task ClearWaitsForTheLatestPartyCommitAndCanRetryAfterCancellation() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms: true);
        await f.Kill(10, party: true);
        await using (var tx = f.Scope.Begin())
        {
            await f.Buffer.BeginAsync(WriteIntent.MonsterKill, [Who, Other], default);
            var before = (await f.Characters.FindProgressAsync(Other, default))!;
            Assert.Equal(1, await f.Characters.SetExperienceAsync(Other, before, 21, default));
            using var cancel = new CancellationTokenSource();
            var cancelled = f.Buffer.FlushPartyAsync([Who], cancel.Token).AsTask();
            Assert.False(cancelled.IsCompleted);
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
            var through = f.Buffer.FlushPartyAsync([Who], default).AsTask();
            Assert.False(through.IsCompleted);
            await tx.CommitAsync(default);
            await through.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.Equal(31, f.Count("SELECT sum(exp) FROM characters"));
        Assert.Equal(2, f.Events);
        Assert.False(f.Buffer.HasPending(Other));
    });

    [Fact]
    public Task RoomFlushCoalescesPartyExperienceAndKeepsFailedFactsForTheNextAttempt() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms: true);
        await f.Kill(4, party: true);
        await f.Kill(6, party: true);
        Assert.Equal(0, f.Stored);
        f.Sql("CREATE TRIGGER deny BEFORE INSERT ON domain_events BEGIN SELECT RAISE(ABORT,'blocked'); END");
        await Assert.ThrowsAsync<SqliteException>(() => f.Buffer.FlushRoomsAsync(default).AsTask());
        Assert.True(f.Buffer.HasPending(Other));
        Assert.Equal(0, f.Stored);
        f.Sql("DROP TRIGGER deny");
        await f.Buffer.FlushRoomsAsync(default);
        await f.Buffer.FlushRoomsAsync(default);
        Assert.Equal(20, f.Count("SELECT sum(exp) FROM characters"));
        Assert.Equal(4, f.Events);
        Assert.False(f.Buffer.HasPending(Who));
        Assert.False(f.Buffer.HasPending(Other));
    });

    [Fact]
    public Task RoomWriterDoesNotDrainAnUnsettledTransactionOrDeferSkills() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms: true);
        await f.Kill(4);
        await using (var tx = f.Scope.Begin())
        {
            await f.Buffer.BeginAsync(WriteIntent.MonsterKill, [Who], default);
            await f.Buffer.FlushRoomsAsync(default);
            Assert.Equal(0, f.Stored);
        }
        await using (var tx = f.Scope.Begin())
        {
            await f.Buffer.BeginAsync(WriteIntent.LearnSkill, [Who], default);
            Assert.False(new SqliteCharacterSkillTable(f.Db).TryStageLearning(Who, 0, [], [new(2,10,3,[])]));
            await tx.CommitAsync(default);
        }
        Assert.Equal(4, f.Stored);
        Assert.Equal(1, f.Events);
    });

    [Fact]
    public Task SameLevelProgressAndFactsAreVisibleTogetherAndAgeFromFirstCommit() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture();
        await f.Kill(10);
        Assert.Equal(10, (await f.Characters.FindProgressAsync(Who, default))!.Experience);
        Assert.Equal(10, (await new SqliteCharacterEntryTable(f.Db).FindEntryAsync(Who, default))!.Experience);
        Assert.Equal(0, f.Stored);
        Assert.Equal(0, f.Events);
        f.Clock.Now += TimeSpan.FromSeconds(59);
        await f.Kill(20);
        await f.FlushDue();
        Assert.Equal(0, f.Stored);
        f.Clock.Now += TimeSpan.FromSeconds(1);
        await f.FlushDue();
        await f.FlushDue();
        Assert.Equal(30, f.Stored);
        Assert.Equal(2, f.Events);
        Assert.False(f.Buffer.HasPending(Who));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RollbackAndFailedFlushLeavePreviousCommittedBatchRetryable(bool rooms) => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms);
        await f.Kill(10);
        await f.Kill(20, commit: false);
        Assert.Equal(10, (await f.Characters.FindProgressAsync(Who, default))!.Experience);
        f.Sql("CREATE TRIGGER deny BEFORE INSERT ON domain_events BEGIN SELECT RAISE(ABORT,'blocked'); END");
        await Assert.ThrowsAsync<SqliteException>(() => f.Barrier(Who));
        Assert.Equal(0, f.Stored);
        Assert.True(f.Buffer.HasPending(Who));
        f.Sql("DROP TRIGGER deny");
        await f.Barrier(Who);
        Assert.Equal(10, f.Stored);
        Assert.Equal(1, f.Events);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AssetWriteOrSubscriptionPromotesAllPriorFactsInTheSameTransaction(bool rooms) => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms);
        await f.Kill(10);
        await f.Kill(2, durable: true, commit: false);
        Assert.Equal(0, f.Stored);
        Assert.Equal(0, f.Count("SELECT bonus_sp FROM characters WHERE character_id=1"));
        await f.Kill(3, durable: true);
        Assert.Equal(13, f.Stored);
        Assert.Equal(2, f.Events);
        await f.Kill(7, subscribed: true);
        Assert.Equal(20, f.Stored);
        Assert.Equal(3, f.Events);
        Assert.Equal(1, f.Count("SELECT count(*) FROM domain_event_deliveries"));
        Assert.False(f.Buffer.HasPending(Who));
    });

    [Fact]
    public Task PromotionInvalidatesTheReadSetForTheWholeParty() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture();
        await using var tx = f.Scope.Begin();
        CharacterId[] owners = [Who, Other];
        await f.Buffer.BeginAsync(WriteIntent.MonsterKill, owners, default);
        foreach (var id in owners)
        {
            var before = (await f.Characters.FindProgressAsync(id, default))!;
            Assert.Equal(1, await f.Characters.SetExperienceAsync(id, before, 30, default));
        }
        await f.Buffer.Unit().PromoteAsync(default);
        foreach (var id in owners)
            Assert.Equal(30, (await f.Characters.FindProgressAsync(id, default))!.Experience);
        await tx.CommitAsync(default);
        Assert.Equal(60, f.Count("SELECT sum(exp) FROM characters"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FullFactBatchForcesACommitWithoutDroppingEvents(bool rooms) => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms);
        for (var i = 0; i < SqliteWriteBuffer.MaxEventsPerBatch; i++)
            await f.Kill(1);
        Assert.False(f.Buffer.HasPending(Who));
        Assert.Equal(SqliteWriteBuffer.MaxEventsPerBatch, f.Stored);
        Assert.Equal(f.Stored, f.Events);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PartyChangesAndLevelUpFlushTheRightPlayersExactlyOnce(bool rooms) => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms);
        await f.Kill(10, party: true);
        await f.Kill(5, party: true);
        await f.Barrier(Other);
        Assert.Equal(15, f.Stored);
        Assert.Equal(15, f.Count("SELECT exp FROM characters WHERE character_id=2"));
        Assert.Equal(4, f.Events);
        await f.Kill(10);
        await f.Barrier(Other);
        Assert.True(f.Buffer.HasPending(Who));
        await using var tx = f.Scope.Begin();
        await f.Buffer.BeginAsync(WriteIntent.MonsterKill, [Who], default);
        Assert.Equal(25, (await f.Characters.FindProgressAsync(Who, default))!.Experience);
        Assert.Equal(1, await f.Characters.SetProgressAsync(Who, 2, 100, default));
        Assert.Equal(2, (await f.Characters.FindProgressAsync(Who, default))!.Level);
        await tx.CommitAsync(default);
        Assert.Equal(100, f.Stored);
        Assert.Equal(5, f.Events);
        Assert.False(f.Buffer.HasPending(Who));
    });

    [Fact]
    public Task PendingSkillsOverlayBothReadersAndNeverReusePersistedPointVersion() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture();
        var skills = new SqliteCharacterSkillTable(f.Db);
        f.Sql("INSERT INTO character_skills VALUES(1,'pve',0,2,10,1,X'45')");
        var version = await f.Characters.FindSkillPointVersionAsync(Who, default);
        await using (var tx = f.Scope.Begin())
        {
            await f.Buffer.BeginAsync(WriteIntent.LearnSkill, [Who], default);
            Assert.True(skills.TryStageLearning(Who, 0, [new(2,10,1,[69])], [new(2,10,3,[69]), new(1,11,2,[])]));
            Assert.Equal(2, (await skills.ReadLevelsAsync(Who, default)).Count);
            await tx.CommitAsync(default);
        }
        Assert.Null(await f.Characters.FindSkillPointVersionAsync(Who, default));
        Assert.Equal(1, f.Count("SELECT count(*) FROM character_skills"));
        var rows = await skills.ReadEntryAsync(Who, default);
        Assert.Equal([2,3], rows.Select(row => row.Level));
        Assert.Equal([(byte)69], rows[1].ExtraValues);
        f.Clock.Now += TimeSpan.FromSeconds(5);
        await f.FlushDue();
        Assert.Equal(5, f.Count("SELECT sum(level) FROM character_skills"));
        Assert.NotEqual(version, await f.Characters.FindSkillPointVersionAsync(Who, default));
        Assert.False(f.Buffer.HasPending(Who));
    });

    [Fact]
    public Task DurableSkillChangesSeeThePreviousLearningAndRollbackRestoresItsBuffer() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture();
        var skills = new SqliteCharacterSkillTable(f.Db);
        await using (var first = f.Scope.Begin())
        {
            await f.Buffer.BeginAsync(WriteIntent.LearnSkill, [Who], default);
            Assert.True(skills.TryStageLearning(Who, 0, [], [new(2,10,3,[])]));
            await first.CommitAsync(default);
        }
        foreach (var commit in new[] { false, true })
        {
            await using var tx = f.Scope.Begin();
            await f.Buffer.BeginAsync(WriteIntent.Durable, [Who], default);
            Assert.False(skills.TryStageLearning(Who, 0, [], [new(2,10,2,[])]));
            Assert.Equal(1, await skills.SetLevelAsync(Who, 0, 2, 1, default));
            if (commit) await tx.CommitAsync(default);
        }
        Assert.Equal(1, f.Count("SELECT level FROM character_skills"));
        Assert.False(f.Buffer.HasPending(Who));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RestartSeesOnlyFlushedWorkAndShutdownDrainsOnce(bool rooms) => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture(rooms);
        await f.Kill(12);
        var cold = new SqliteCharacterTable(new SqliteDatabase(f.Path, TestRequired.TransactionScope()));
        Assert.Equal(0, (await cold.FindProgressAsync(Who, default))!.Experience);
        await f.Buffer.DrainAfterStopAsync(default);
        await f.Buffer.DrainAfterStopAsync(default);
        Assert.Equal(12, (await cold.FindProgressAsync(Who, default))!.Experience);
        Assert.Equal(1, f.Events);
    });

    [Fact]
    public Task ExternalChangeFailsClosedWithoutOverwritingProgress() => TestGameplay.RunAsync(async () =>
    {
        using var f = new Fixture();
        await f.Kill(10);
        f.Sql("UPDATE characters SET exp=3 WHERE character_id=1");
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Barrier(Who));
        Assert.Equal(3, f.Stored);
        Assert.Equal(0, f.Events);
        Assert.True(f.Buffer.HasPending(Who));
    });

    private sealed class ManualClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture : IDisposable
    {
        public readonly DomainTransactionScope Scope = TestRequired.TransactionScope();
        public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"tier-{Guid.NewGuid():N}.db");
        public readonly SqliteDatabase Db;
        public readonly ManualClock Clock = new();
        public readonly SqliteWriteBuffer Buffer;
        public readonly SqliteCharacterTable Characters;
        private readonly SqliteConnection link;
        public int Stored => Count("SELECT exp FROM characters WHERE character_id=1");
        public int Events => Count("SELECT count(*) FROM domain_events");

        public Fixture(bool rooms = false, bool memory = false)
        {
            Db = new(Path, Scope);
            Buffer = Db.EnableBuffer(Clock, rooms, memory);
            Characters = new(Db);
            link = new(Db.ConnectionString);
            link.Open();
            Sql("""
                INSERT INTO accounts(account_id,m_id) VALUES(1,'first'),(2,'second');
                INSERT INTO characters(character_id,account_id,name) VALUES(1,1,'first'),(2,2,'second');
                """);
        }

        public void Sql(string text)
        {
            using var command = link.CreateCommand();
            command.CommandText = text;
            command.ExecuteNonQuery();
        }

        public int Count(string text)
        {
            using var command = link.CreateCommand();
            command.CommandText = text;
            return Convert.ToInt32(command.ExecuteScalar());
        }

        public async Task Kill(int gain, bool commit = true, bool durable = false, bool subscribed = false, bool party = false, KillSnapshot? snapshot = null)
        {
            var events = new SqliteDomainEventPersistence(Db);
            await using var tx = Scope.Begin();
            CharacterId[] owners = party ? [Who, Other] : [Who];
            await Buffer.BeginAsync(WriteIntent.MonsterKill, owners, default);
            foreach (var id in owners)
            {
                var before = (await Characters.FindProgressAsync(id, default))!;
                Assert.Equal(1, await Characters.SetExperienceAsync(id, before, before.Experience + gain, default));
                Assert.Equal(before.Experience + gain, (await Characters.FindProgressAsync(id, default))!.Experience);
                await events.AppendAsync(new(Guid.NewGuid(), Guid.NewGuid(), Clock.Now, Guid.NewGuid(),
                    "character.monster-defeated", 1, "{}"), subscribed ? [new("test", null)] : [], default);
            }
            if (snapshot is not null) await Buffer.LearnAsync(snapshot, default);
            if (durable) await Db.ExecuteAsync("UPDATE characters SET bonus_sp=1 WHERE character_id=1", _ => { }, default);
            if (commit) await tx.CommitAsync(default);
        }

        public async Task FlushDue()
        {
            await using var tx = Scope.Begin();
            await Buffer.FlushDueAsync(default);
            await tx.CommitAsync(default);
        }

        public async Task Barrier(CharacterId owner)
        {
            await using var tx = Scope.Begin();
            await Buffer.BeginAsync(WriteIntent.Durable, [owner], default);
            await tx.CommitAsync(default);
        }

        public void Dispose()
        {
            SqliteConnection.ClearPool(link);
            link.Dispose();
            File.Delete(Path);
        }
    }
}
