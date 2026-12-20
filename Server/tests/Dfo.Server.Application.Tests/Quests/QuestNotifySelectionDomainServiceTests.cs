using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Quests;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Persistence.Characters;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Quests;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Application.Tests.Quests;

public sealed class QuestNotifySelectionDomainServiceTests
{
    [Fact]
    [Trait("Category", "Unit")]
    public void Entry_projection_preserves_quest_notify_slot_order_instead_of_sorting_by_id()
    {
        var projection = new CharacterSkillQuestEntryProjection();
        var skills = new CharacterSkillStorageRecord(0, 0, 0, [], [], []);
        var quests = new CharacterQuestStorageRecord([], [13511, 2005, 1016, 102], []);

        var (_, questEntry) = projection.Build(skills, quests);

        Assert.Equal([13511, 2005, 1016, 102], questEntry.NotificationQuestIds);
    }

    [Fact]
    [Trait("Category", "Unit")]
    public async Task Domain_service_validates_bounds_uniqueness_and_archive_existence()
    {
        var log = new InMemoryTrackLog();
        var service = new QuestNotifySelectionDomainService(
            new FixedLogService(log),
            new KnownDefinitions([102, 1016, 2005, 13511, 20001]));

        Assert.True(await service.SaveAsync(new AccountId(1), new CharacterId(10), [13511, 1016, 102], CancellationToken.None));
        Assert.Equal([13511, 1016, 102], log.LastTracked!);

        // Empty list clears tracked quests.
        Assert.True(await service.SaveAsync(new AccountId(1), new CharacterId(10), [], CancellationToken.None));
        Assert.Empty(log.LastTracked!);

        // Over max slots (5 > 4)
        Assert.False(await service.SaveAsync(new AccountId(1), new CharacterId(10), [13511, 2005, 1016, 102, 20001], CancellationToken.None));
        // Non-positive quest ID
        Assert.False(await service.SaveAsync(new AccountId(1), new CharacterId(10), [0], CancellationToken.None));
        Assert.False(await service.SaveAsync(new AccountId(1), new CharacterId(10), [-5], CancellationToken.None));
        // Duplicate quest ID
        Assert.False(await service.SaveAsync(new AccountId(1), new CharacterId(10), [13511, 1016, 13511], CancellationToken.None));
        // Unknown quest ID absent from definitions
        Assert.False(await service.SaveAsync(new AccountId(1), new CharacterId(10), [13511, 99999], CancellationToken.None));

        Assert.Equal(2, log.TrackCalls);
    }

    [Fact]
    public async Task Sqlite_store_and_entry_projection_preserve_reverse_id_order_and_isolate_characters()
    {
        var databasePath = Path.Combine(Path.GetTempPath(), $"dfo-quest-notify-{Guid.NewGuid():N}.db");
        try
        {
            var database = new SqliteDatabase(databasePath, TestRequired.TransactionScope());
            await using (var conn = new SqliteConnection(SqliteTestPools.ConnectionString(databasePath)))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO characters(character_id, account_id, slot_index, name, job, grow_type, level, exp)
                    VALUES(101, 1, 0, 'CharA', 0, 0, 85, 0),
                          (102, 1, 1, 'CharB', 0, 0, 85, 0);
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            var transactions = new QuestLogTests.SwappableTransactionAccessor();
            var store = new SqliteQuestDomainStore(databasePath);
            var logs = new CharacterQuestLogDomainService(store, new AmbientStoreAccess(transactions), TimeProvider.System);
            var service = new QuestNotifySelectionDomainService(logs, new KnownDefinitions([102, 1016, 2005, 13511]));
            var notifyTable = new SqliteCharacterQuestNotifyTable(database);
            var projection = new CharacterSkillQuestEntryProjection();

            Assert.True(await service.SaveAsync(new AccountId(1), new CharacterId(101), [13511, 1016, 102], CancellationToken.None));
            Assert.True(await service.SaveAsync(new AccountId(1), new CharacterId(102), [2005, 102], CancellationToken.None));
            await transactions.Open.CommitAsync(CancellationToken.None);
            transactions.Reopen();

            var rowsA = await notifyTable.ReadAsync(new CharacterId(101), CancellationToken.None);
            var rowsB = await notifyTable.ReadAsync(new CharacterId(102), CancellationToken.None);
            var (_, entryA) = projection.Build(new CharacterSkillStorageRecord(0, 0, 0, [], [], []), new CharacterQuestStorageRecord([], rowsA, []));
            var (_, entryB) = projection.Build(new CharacterSkillStorageRecord(0, 0, 0, [], [], []), new CharacterQuestStorageRecord([], rowsB, []));

            Assert.Equal([13511, 1016, 102], entryA.NotificationQuestIds);
            Assert.Equal([2005, 102], entryB.NotificationQuestIds);

            // Clear CharA (count = 0) and confirm CharB stays intact.
            Assert.True(await service.SaveAsync(new AccountId(1), new CharacterId(101), [], CancellationToken.None));
            await transactions.Open.CommitAsync(CancellationToken.None);

            Assert.Empty(await notifyTable.ReadAsync(new CharacterId(101), CancellationToken.None));
            Assert.Equal([2005, 102], await notifyTable.ReadAsync(new CharacterId(102), CancellationToken.None));
        }
        finally
        {
            SqliteTestPools.ClearOwned(databasePath);
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var path = databasePath + suffix;
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }

    private sealed class FixedLogService(IQuestLog log) : ICharacterQuestLogDomainService
    {
        public IQuestLog LogOf(AccountId accountId, CharacterId characterId) => log;
    }

    private sealed class InMemoryTrackLog : IQuestLog
    {
        public int TrackCalls { get; private set; }
        public int[]? LastTracked { get; private set; }

        public CharacterId CharacterId => new(10);
        public ValueTask<IReadOnlyList<CarriedQuest>> CarriedAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<CarriedQuest>>([]);
        public ValueTask<CarriedQuest?> FindCarriedAsync(int questId, CancellationToken ct) => ValueTask.FromResult<CarriedQuest?>(null);
        public ValueTask<IReadOnlyList<ClearedQuest>> ClearedAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<ClearedQuest>>([]);
        public ValueTask<IReadOnlyList<int>> TrackedAsync(CancellationToken ct) => ValueTask.FromResult<IReadOnlyList<int>>(LastTracked ?? []);
        public ValueTask<QuestAcceptance> AcceptAsync(QuestDefinition definition, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<bool> RecordProgressAsync(CarriedQuest asLastSeen, int triggerValue, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<QuestAdvance> AdvanceAsync(QuestDefinition definition, byte selector, bool increment, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<bool> CompleteAsync(int questId, byte mark, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask<bool> GiveUpAsync(int questId, CancellationToken ct) => throw new NotSupportedException();
        public ValueTask ForgetAsync(IReadOnlySet<int> questIds, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask TrackAsync(IReadOnlyList<int> questIds, CancellationToken ct)
        {
            TrackCalls++;
            LastTracked = [.. questIds];
            return ValueTask.CompletedTask;
        }
    }

    private sealed class KnownDefinitions(IEnumerable<int> knownIds) : IQuestDefinitionDomainService
    {
        private readonly HashSet<int> known = [.. knownIds];

        public ValueTask<QuestDefinition?> FindAsync(int questId, CancellationToken ct) =>
            ValueTask.FromResult(known.Contains(questId)
                ? new QuestDefinition(
                    questId, $"Quest {questId}", QuestGrade.Normal, null, null, null, null, null,
                    [], "", "", null, null, null, null, null, null, null,
                    [], [], [], [])
                : null);

        public QuestParameters RewardParameters() => throw new NotSupportedException();

        public QuestRewardResolution ResolveRewards(
            QuestDefinition definition,
            QuestRewardCandidate candidate,
            ushort rewardSelection,
            ushort completionCount) =>
            throw new NotSupportedException();
    }
}
