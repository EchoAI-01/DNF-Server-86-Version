using System.Collections.Frozen;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;

namespace Dfo.Server.Application.World;

internal sealed class AntonConquestRuleService(IAntonConquestContentSource source, ITownDefinitionSource towns)
    : IAntonConquestRuleService
{
    private readonly Lazy<CatalogIndex> index = new(() => CatalogIndex.Build(source.Read()));

    public async ValueTask<bool> IsGateAsync(TownAreaKey origin, CancellationToken ct)
    {
        var town = await towns.GetAsync(origin.TownId, ct).ConfigureAwait(false);
        return town?.AreaAt(origin.AreaId) is { Kind: TownAreaKind.DungeonGate, Operand1: var key }
            && SupportsSequence(key);
    }

    public bool SupportsDungeon(int dungeonId) => index.Value.ByDungeon.ContainsKey(dungeonId);

    public bool SupportsSequence(int sequenceKey) => index.Value.BySequence.ContainsKey(sequenceKey);

    public AntonConquestSequenceDefinition? FindByDungeon(int dungeonId) =>
        index.Value.ByDungeon.GetValueOrDefault(dungeonId);

    public AntonConquestSequenceDefinition? FindBySequence(int sequenceKey) =>
        index.Value.BySequence.GetValueOrDefault(sequenceKey);

    public IReadOnlyList<int> RequiredUnlockQuests(int dungeonId) =>
        FindByDungeon(dungeonId) is { } sequence ? AntonConquestRules.RequiredUnlockQuests(sequence) : [];

    public IReadOnlyList<int> PrerequisitesFor(int dungeonId) =>
        FindByDungeon(dungeonId) is { } sequence ? AntonConquestRules.PrerequisitesFor(sequence, dungeonId) : [];

    public bool IsDailyDropLimitedMonster(int dungeonId, int monsterId) =>
        FindByDungeon(dungeonId) is { } sequence && sequence.MonsterIds.Contains(monsterId);

    public bool IsRewardableDungeon(int dungeonId) =>
        FindByDungeon(dungeonId) is { } sequence && sequence.RewardableDungeonIds.Contains(dungeonId);

    public AntonConquestSyncState? BuildSyncState(int sequenceKey, IReadOnlySet<int> clearedDungeons) =>
        FindBySequence(sequenceKey) is { } sequence
            ? AntonConquestRules.BuildSyncState(sequence, clearedDungeons)
            : null;

    public AntonAwakeningRewardDraw? DrawAwakeningReward(int dungeonId, ulong seed) =>
        FindByDungeon(dungeonId) is { } sequence
            ? AntonConquestRules.DrawAwakeningReward(sequence, dungeonId, seed)
            : null;

    public IReadOnlyList<int> SequenceKeys => index.Value.SequenceKeys;

    private sealed record CatalogIndex(
        IReadOnlyList<int> SequenceKeys,
        FrozenDictionary<int, AntonConquestSequenceDefinition> BySequence,
        FrozenDictionary<int, AntonConquestSequenceDefinition> ByDungeon)
    {
        public static CatalogIndex Build(AntonConquestCatalog catalog)
        {
            var bySequence = new Dictionary<int, AntonConquestSequenceDefinition>();
            var byDungeon = new Dictionary<int, AntonConquestSequenceDefinition>();
            var keys = new List<int>();
            foreach (var sequence in catalog.Sequences)
            {
                if (!bySequence.TryAdd(sequence.SequenceKey, sequence))
                    throw new InvalidDataException($"Duplicate Anton Conquest sequence {sequence.SequenceKey}.");
                keys.Add(sequence.SequenceKey);
                foreach (var dungeonId in sequence.DungeonIds)
                {
                    if (!byDungeon.TryAdd(dungeonId, sequence))
                        throw new InvalidDataException($"Dungeon {dungeonId} belongs to more than one Anton Conquest sequence.");
                }
            }
            return new(keys, bySequence.ToFrozenDictionary(), byDungeon.ToFrozenDictionary());
        }
    }
}
