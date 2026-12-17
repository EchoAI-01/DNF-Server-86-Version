using System.Collections.Immutable;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.World;

public sealed record AntonConquestRewardEntry(int ItemId, int Weight, int Count);

public sealed record AntonConquestRewardGroup(
    int Weight,
    int RewardGroupItemId,
    byte CardState,
    ImmutableArray<AntonConquestRewardEntry> Entries);

public sealed record AntonConquestSequenceDefinition(
    int SequenceKey,
    bool ShowIndividualProcess,
    DungeonDifficulty Difficulty,
    ImmutableArray<int> DungeonIds,
    ImmutableHashSet<int> MonsterIds,
    ImmutableHashSet<int> EntranceExceptDungeonIds,
    ImmutableHashSet<int> RewardableDungeonIds,
    ImmutableHashSet<int> AlwaysVisibleDungeonIds,
    ImmutableArray<AntonConquestRewardGroup> ClearRewardGroups);

public sealed record AntonConquestCatalog(
    ImmutableArray<AntonConquestSequenceDefinition> Sequences);

public interface IAntonConquestContentSource
{
    AntonConquestCatalog Read();
}

public sealed record AntonConquestRunPlan(
    int SequenceKey,
    DateOnly EntryDay,
    bool ShowIndividualProcess,
    bool IsRewardable);

public sealed record AntonConquestSyncState(
    int SequenceKey,
    byte Progress,
    uint RouteMask,
    IReadOnlyList<CharacterDungeonProgressState> Permissions);

public sealed record AntonAwakeningRewardDraw(
    int GroupKey,
    int RewardableDungeonId,
    int RewardGroupItemId,
    byte CardType,
    int ItemId,
    int Quantity);

public sealed record AntonAwakeningRewardGrantEntry(
    CharacterId CharacterId,
    ushort WireUserId,
    byte CardType,
    uint Flags,
    int ItemId,
    int Quantity,
    IReadOnlyList<ItemDeliveryAddition> Landed,
    bool DeliveredToMailbox);

public interface IAntonConquestRuleService
{
    ValueTask<bool> IsGateAsync(TownAreaKey origin, CancellationToken ct);
    IReadOnlyList<int> SequenceKeys { get; }
    bool SupportsDungeon(int dungeonId);
    bool SupportsSequence(int sequenceKey);
    AntonConquestSequenceDefinition? FindByDungeon(int dungeonId);
    AntonConquestSequenceDefinition? FindBySequence(int sequenceKey);
    IReadOnlyList<int> RequiredUnlockQuests(int dungeonId);
    IReadOnlyList<int> PrerequisitesFor(int dungeonId);
    bool IsDailyDropLimitedMonster(int dungeonId, int monsterId);
    bool IsRewardableDungeon(int dungeonId);
    AntonConquestSyncState? BuildSyncState(int sequenceKey, IReadOnlySet<int> clearedDungeons);
    AntonAwakeningRewardDraw? DrawAwakeningReward(int dungeonId, ulong seed);
}

public interface IAntonConquestDomainService : IDungeonBossClearHook
{
    ValueTask<bool> IsSelectingAsync(SelectedSessionIdentity session, CancellationToken ct);
    bool SupportsDungeon(int dungeonId);
    bool SupportsSequence(int sequenceKey);
    ValueTask<DungeonEntryAttempt> EnterAsync(DungeonEntryContext context, CancellationToken ct);
    ValueTask<AntonConquestSyncState?> ReadSyncStateAsync(CharacterId character, int sequenceKey, DateTimeOffset at, CancellationToken ct);
    ValueTask<IReadOnlyList<AntonConquestSyncState>> ReadAllSyncStatesAsync(CharacterId character, DateTimeOffset at, CancellationToken ct);
    ValueTask<IReadOnlyList<RolledDrop>> PrepareDailyMonsterDropsAsync(DungeonActorDeathClaim death,
        IReadOnlyDictionary<CharacterId, byte> levels, CancellationToken ct);
    ValueTask<IReadOnlyList<AntonAwakeningRewardGrantEntry>> GrantAwakeningRewardsAsync(
        DungeonRunId runId, IReadOnlyList<SelectedSessionIdentity> participants, CancellationToken ct);
}
