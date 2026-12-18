using System.Collections.Frozen;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Achievements;

internal sealed class AchievementRuleService(IAchievementDefinitionSource source,
    IItemCatalogSource items, ICreatureRuleService creatures) : IAchievementRuleService
{
    public bool CanCheckSnapshot(AchievementDefinition d) => d.SupportedRestrictions && d.Condition.Count == 1 && (d.Condition.Type switch
    {
        "level up" => d.Condition.Values.Count == 1 && d.Condition.Values[0] > 0,
        "first grow" or "awakening" => d.Condition.Values.Count == 0,
        "clear quest" or "clearquest" => d.Condition.Values.Count > 0 && d.Condition.Values.All(x => x > 0),
        "seeking" => d.Condition.Values.Count > 0 && d.Condition.Values.Count % 2 == 0
            && (d.Condition.Values.Where((_, i) => i % 2 == 0).All(x => x > 0)
                || d.Condition.Values.Count == 2 && d.Condition.Values[0] == -7 && d.Condition.SubType is -1 or 25)
            && d.Condition.Values.Where((_, i) => i % 2 == 1).All(x => x > 0),
        "equipped item" => d.Condition.SubType == 0 && d.EquipmentSlots.Count > 0
            && d.Condition.Values.Count == d.EquipmentSlots.Count * 2 && d.EquipmentSlots.All(x => EquipmentSlot(x) is not null),
        _ => false,
    });
    public async ValueTask<bool?> IsSatisfiedAsync(AchievementDefinition d, AchievementCharacterFacts f, CancellationToken ct)
    {
        if (!CanCheckSnapshot(d)) return null;
        if (d.RequiresHardcore is { } mode && f.Hardcore != mode) return f.Hardcore is null ? null : false;
        var c = d.Condition;
        switch (c.Type)
        {
            case "level up": return f.Level >= c.Values[0];
            case "first grow": return f.Career is { } career ? career.GrowType > 0 : null;
            case "awakening": return f.Career is { } awakened ? awakened.Awakening > 0 : null;
            case "clear quest": case "clearquest": return c.Values.All(f.ClearedQuests.Contains);
            case "seeking":
                if (c.Values[0] == -7)
                {
                    if (c.SubType != 25) return f.AvatarCount is { } count ? count >= c.Values[1] : null;
                    var pets = 0;
                    foreach (var item in f.CreatureItems)
                    {
                        var rule = await creatures.GetAsync(item, ct);
                        if (rule is null) return null;
                        if (!rule.IsEgg) pets++;
                    }
                    return pets >= c.Values[1];
                }
                for (var i = 0; i < c.Values.Count; i += 2)
                    if (f.ItemCounts.GetValueOrDefault(c.Values[i]) < c.Values[i + 1]) return false;
                return true;
            case "equipped item":
                for (var i = 0; i < d.EquipmentSlots.Count; i++)
                {
                    var equipped = f.EquippedItems.FirstOrDefault(x => x.Slot == new BusinessSlot(BusinessInventorySpace.WornEquipment, EquipmentSlot(d.EquipmentSlots[i])!.Value));
                    if (equipped is null) return false;
                    var entry = await items.FindAsync(equipped.ItemId, ct);
                    if (entry?.Rarity is not { } rarity || entry.Level is not { } level) return null;
                    // PVF rarity 5 is Chronicle, explicitly excluded by these title rules.
                    if (rarity == 5 || rarity < c.Values[2 * i] || level < c.Values[2 * i + 1]) return false;
                }
                return true;
            default: return null;
        }
    }
    private static int? EquipmentSlot(string name) => name switch
    {
        "weapon" => 0, "coat" => 2, "shoulder" => 3, "pants" => 4, "shoes" => 5, "waist" => 6,
        "amulet" => 7, "wrist" => 8, "ring" => 9, "support" => 10, "magic stone" => 11, _ => null,
    };
    public IReadOnlyList<AchievementDefinition> Catalog() => Index().Catalog;
    public bool IsKnown(int achievementId) => Index().Known.Contains(achievementId);
    public IReadOnlyList<AchievementDefinition> ClearQuestRules() => Index().ClearQuests;

    public IReadOnlySet<int> CompletedFromFacts(IReadOnlyList<AchievementProgress> progress,
        IReadOnlySet<int> clearedQuests, IReadOnlySet<int> activatedTitles)
    {
        var index = Index();
        var known = index.Known;
        var stored = new HashSet<int>();
        foreach (var row in progress)
            if (row.Completed && known.Contains(row.AchievementId)) stored.Add(row.AchievementId);
        var confirmed = new HashSet<int>();
        foreach (var id in activatedTitles)
            if (known.Contains(id)) confirmed.Add(id);
        if (stored.Count == 0) return confirmed;
        foreach (var d in index.Catalog)
            if (stored.Contains(d.Id) && !IsClearQuest(d)) confirmed.Add(d.Id);
        // Task IDs use the real cleared log, never obsolete automatic achievement rows.
        for (var pass = 0; pass < index.Catalog.Count; pass++)
        {
            var before = confirmed.Count;
            foreach (var d in index.ClearQuests)
                if (stored.Contains(d.Id) && d.SupportedRestrictions && d.Condition.Values.Count > 0
                    && AllCleared(d.Condition.Values)) confirmed.Add(d.Id);
            if (before == confirmed.Count) break;
        }
        return confirmed;

        bool AllCleared(IReadOnlyList<int> quests)
        {
            foreach (var id in quests)
                if (id <= 0 || !(known.Contains(id) ? confirmed.Contains(id) : clearedQuests.Contains(id))) return false;
            return true;
        }
    }

    internal static bool IsClearQuest(AchievementDefinition d) => d.Condition.Type is "clear quest" or "clearquest";

    private CatalogIndex? index;

    /// <summary>What every reading derives from the catalog, derived once per catalog the source hands out.</summary>
    private CatalogIndex Index()
    {
        var catalog = source.Load();
        var kept = this.index;
        if (kept is not null && ReferenceEquals(kept.Catalog, catalog)) return kept;
        return this.index = new CatalogIndex(catalog);
    }

    public IReadOnlyList<AchievementDefinition> ContributorsOf(CharacterGameplayFact fact)
    {
        var index = Index();
        return fact.Kind switch
        {
            "monster.defeated" => index.HuntsByMonster.TryGetValue(fact.SubjectId, out var hunts) ? hunts : index.HuntsOfAnyMonster,
            "item.used" or "material.consumed" => index.ItemUses,
            "raid.phase-cleared" => index.RaidPhases,
            "dungeon.cleared" => index.DungeonClears,
            _ => [],
        };
    }

    private sealed class CatalogIndex
    {
        public CatalogIndex(IReadOnlyList<AchievementDefinition> catalog)
        {
            Catalog = catalog;
            Known = catalog.Select(x => x.Id).ToFrozenSet();
            ClearQuests = catalog.Where(IsClearQuest).ToArray();
            AchievementDefinition[] Of(params string[] types) =>
                catalog.Where(x => types.Contains(x.Condition.Type)).ToArray();
            // A hunt names its monster third; a negative one is any monster. Each monster's list keeps
            // the any-monster hunts in their catalog places, so a kill reads one list either way.
            var hunts = Of("hunt monster", "huntmonster").Where(x => x.Condition.Values.Count == 4).ToArray();
            HuntsOfAnyMonster = hunts.Where(x => x.Condition.Values[2] < 0).ToArray();
            HuntsByMonster = hunts.Select(x => x.Condition.Values[2]).Where(x => x >= 0).Distinct()
                .ToFrozenDictionary(m => m, m => hunts.Where(x => x.Condition.Values[2] < 0 || x.Condition.Values[2] == m).ToArray());
            ItemUses = Of("use item", "useitem");
            RaidPhases = Of(RaidPhaseClearObjectives.Type);
            DungeonClears = Of("condition under clear", "conditionunderclear");
        }

        public IReadOnlyList<AchievementDefinition> Catalog { get; }
        public FrozenSet<int> Known { get; }
        public IReadOnlyList<AchievementDefinition> ClearQuests { get; }
        public FrozenDictionary<int, AchievementDefinition[]> HuntsByMonster { get; }
        public AchievementDefinition[] HuntsOfAnyMonster { get; }
        public AchievementDefinition[] ItemUses { get; }
        public AchievementDefinition[] RaidPhases { get; }
        public AchievementDefinition[] DungeonClears { get; }
    }
    // A21 checks the run's consumable history locally for these two title objectives.
    public bool IsClientReportedClear(AchievementDefinition d) => d.Id is 6548 or 6557 && d.SupportedRestrictions
        && d.Condition is { Type: "condition under clear" or "conditionunderclear", SubType: 13,
            Values.Count: 4, Count: > 0 and <= ushort.MaxValue };

    public bool IsSupported(AchievementDefinition d) => d.SupportedRestrictions && d.Condition.Count is > 0 and <= ushort.MaxValue && (d.Condition.Type switch
    {
        "hunt monster" or "huntmonster" => d.Condition.Values.Count == 4 && d.Condition.Values[3] is > 0 and <= ushort.MaxValue,
        "clear quest" or "clearquest" => d.Condition.Values.Count > 0 && d.Condition.Values.All(x => x > 0),
        "use item" or "useitem" => d.Condition.Values.Count == 3 && d.Condition.Values[0] == 1 && d.Condition.Values[1] > 0 && d.Condition.Values[2] == 1,
        RaidPhaseClearObjectives.Type => d.Condition.Values is { Count: 3 } raid
            && raid[0] is 0 or 1 && raid[1] is > 0 and <= 511 && raid[2] is >= -1 and <= 2,
        "condition under clear" or "conditionunderclear" => IsClientReportedClear(d)
            || d.Condition.SubType == 6 && d.Condition.Values.Count == 3 && d.Condition.Values[2] is > 0 and <= ushort.MaxValue,
        _ => false,
    });
    public int InitialRemaining(AchievementDefinition d)
    {
        var c = d.Condition;
        var amount = c.Type switch
        {
            "hunt monster" or "huntmonster" when c.Values.Count == 4 => c.Values[3],
            "condition under clear" or "conditionunderclear" when c.SubType == 6 && c.Values.Count == 3 => c.Values[2],
            RaidPhaseClearObjectives.Type when c.Values.Count == 3 => c.Values[1],
            _ => c.Count,
        };
        // The native achievement list has u16 counters. Unsupported/malformed rules remain blocked.
        return Math.Clamp(amount, 1, ushort.MaxValue);
    }
    public int Contribution(AchievementDefinition d, CharacterGameplayFact f)
    {
        if (!IsSupported(d) || f.Count <= 0) return 0;
        var c = d.Condition; var v = c.Values;
        var matches = c.Type switch
        {
            "hunt monster" or "huntmonster" => f.Kind == "monster.defeated"
                && (v[0] < 0 || v[0] == f.DungeonId) && (v[1] < 0 || f.Difficulty >= v[1]) && (v[2] < 0 || v[2] == f.SubjectId),
            "use item" or "useitem" => f.Kind is "item.used" or "material.consumed" && v[1] == f.SubjectId,
            RaidPhaseClearObjectives.Type => f.Kind == "raid.phase-cleared" && v[0] == f.SubjectId
                && (v[2] == -1 || v[2] == f.RaidRole),
            "condition under clear" or "conditionunderclear" when c.SubType == 6 => f.Kind == "dungeon.cleared"
                && (v[0] < 0 || v[0] == f.DungeonId) && (v[1] < 0 || f.Difficulty >= v[1]),
            _ => false,
        };
        return matches ? (int)Math.Min(ushort.MaxValue, (long)f.Count * (c.Type is "use item" or "useitem" ? v[2] : 1)) : 0;
    }
}

internal sealed class TitleBookRuleService(ITitleBookDefinitionSource source, IPackageOpeningDefinitionSource items) : ITitleBookRuleService
{
    public IReadOnlyList<TitleBookCategoryDefinition> Catalog() => source.Load();

    public bool IsAchievementTitle(int itemId) => itemId > 0 && Index().AchievementTitleIds.Contains(itemId);

    /// <summary>The achievements whose every title slot is unlocked.</summary>
    public IReadOnlySet<int> ActivatedAchievements(IReadOnlySet<(int Category, int Index)> unlockedSlots)
    {
        if (unlockedSlots.Count == 0) return FrozenSet<int>.Empty;
        var activated = new HashSet<int>();
        foreach (var (achievement, slots) in Index().Achievements)
        {
            var all = true;
            foreach (var slot in slots)
                if (!unlockedSlots.Contains(slot)) { all = false; break; }
            if (all) activated.Add(achievement);
        }
        return activated;
    }

    private SlotIndex? index;

    /// <summary>The title slots of each achievement, grouped once per catalog the source hands out.</summary>
    private SlotIndex Index()
    {
        var catalog = source.Load();
        var kept = this.index;
        if (kept is not null && ReferenceEquals(kept.Catalog, catalog)) return kept;
        return this.index = new SlotIndex(catalog);
    }

    private sealed class SlotIndex(IReadOnlyList<TitleBookCategoryDefinition> catalog)
    {
        public IReadOnlyList<TitleBookCategoryDefinition> Catalog { get; } = catalog;
        public IReadOnlyList<(int Achievement, (int Category, int Index)[] Slots)> Achievements { get; } =
            catalog.SelectMany(x => x.Slots).Where(x => x.SlotType >= 0 && x.QuestId > 0)
                .GroupBy(x => x.QuestId)
                .Select(g => (g.Key, g.Select(s => (s.Category, s.Index)).ToArray())).ToArray();
        public FrozenSet<int> AchievementTitleIds { get; } =
            catalog.SelectMany(x => x.Slots)
                .Where(x => x.SlotType >= 0 && x.QuestId > 0)
                .SelectMany(x => x.ItemIds)
                .Where(id => id > 0)
                .ToFrozenSet();
    }
    public ValueTask<OpeningRewardItemDefinition?> RewardTemplateAsync(int itemId, CancellationToken ct) => items.GetRewardAsync(itemId, ct);
}
