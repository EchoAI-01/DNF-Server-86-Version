using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Achievements;

// Eligibility, prerequisites and dependency reconciliation still belong to the consumer.
// Only exclude facts with no possible objective in this server's content.
internal sealed class AchievementInterests(IAchievementRuleService rules)
{
    private sealed record Index(AchievementDefinition[] Hunts, HashSet<int> Materials);
    private Index? index;

    private Index Load()
    {
        if (Volatile.Read(ref index) is { } current) return current;
        var hunts = new List<AchievementDefinition>();
        var materials = new HashSet<int>();
        foreach (var definition in rules.Catalog())
        {
            var condition = definition.Condition;
            if (condition.Type is "hunt monster" or "huntmonster") hunts.Add(definition);
            if (condition.Type != "seeking" || !rules.CanCheckSnapshot(definition)) continue;
            for (var i = 0; i < condition.Values.Count; i += 2)
                if (condition.Values[i] > 0) materials.Add(condition.Values[i]);
        }
        var built = new Index(hunts.ToArray(), materials);
        return Interlocked.CompareExchange(ref index, built, null) ?? built;
    }

    internal bool Matches(MonsterDefeated kill)
    {
        if (rules is not IContentReadiness { IsLoaded: true }) return true;
        var fact = new CharacterGameplayFact(kill.CharacterId, "monster.defeated", kill.MonsterId,
            1, kill.DungeonId, kill.Difficulty);
        foreach (var hunt in Load().Hunts)
            if (rules.Contribution(hunt, fact) > 0) return true;
        return false;
    }

    internal bool Matches(InventoryContentsChanged change)
    {
        if (change.ChangedItemIds.IsDefaultOrEmpty || !change.Container.TryGetOwner(out _, out var type)
            || type is not (InventoryContainerType.Main or InventoryContainerType.SharedMaterial)) return true;
        if (rules is not IContentReadiness { IsLoaded: true }) return true;
        var materials = Load().Materials;
        foreach (var id in change.ChangedItemIds)
            if (materials.Contains(id)) return true;
        return false;
    }
}
