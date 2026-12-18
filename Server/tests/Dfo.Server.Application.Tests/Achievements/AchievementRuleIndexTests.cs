using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Application.Achievements;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Achievements;

/// <summary>What the rules derive from a catalog is derived from the one the source hands out now.</summary>
public sealed class AchievementRuleIndexTests
{
    [Fact]
    public void The_rules_answer_from_the_catalog_the_source_hands_out_now()
    {
        var source = new Catalogs
        {
            Achievements = [new(1, 1, 99, new("clear quest", -1, [10], 1), []), new(3, 1, 99, new("level up", -1, [70], 1), [])],
            Titles = [new(0, 20, [new(0, 1, 0, 1, [5]), new(0, 2, 0, 1, [6]), new(0, 3, 0, 2, [7]), new(0, 4, -1, 3, [8])])],
        };
        var rules = new AchievementRuleService(source, TestRequired.Absent<IItemCatalogSource>(), TestRequired.Absent<ICreatureRuleService>());
        var titles = new TitleBookRuleService(source, TestRequired.Absent<IPackageOpeningDefinitionSource>());

        Assert.True(rules.IsKnown(1));
        Assert.False(rules.IsKnown(2));
        Assert.Equal([1], rules.ClearQuestRules().Select(x => x.Id));
        Assert.Empty(titles.ActivatedAchievements(new HashSet<(int, int)>()));
        // Achievement 1 has two slots and needs both; a slot of no type activates nothing.
        Assert.Equal([2], titles.ActivatedAchievements(new HashSet<(int, int)> { (0, 1), (0, 3), (0, 4) }));
        Assert.Equal([1, 2], titles.ActivatedAchievements(new HashSet<(int, int)> { (0, 1), (0, 2), (0, 3) }).Order());
        Assert.True(titles.IsAchievementTitle(5));
        Assert.True(titles.IsAchievementTitle(7));
        Assert.False(titles.IsAchievementTitle(8)); // SlotType == -1 disabled slot
        Assert.False(titles.IsAchievementTitle(99));

        source.Achievements = [new(2, 1, 99, new("clearquest", -1, [10], 1), [])];
        source.Titles = [new(0, 20, [new(0, 1, 0, 1, [5])]), new(4, 10, [new(4, 0, 1, -1, [99, -1])])];

        Assert.False(rules.IsKnown(1));
        Assert.True(rules.IsKnown(2));
        Assert.Equal([2], rules.ClearQuestRules().Select(x => x.Id));
        Assert.Equal([1], titles.ActivatedAchievements(new HashSet<(int, int)> { (0, 1) }));
        Assert.True(titles.IsAchievementTitle(5));
        Assert.False(titles.IsAchievementTitle(7));
        Assert.False(titles.IsAchievementTitle(99)); // QuestId <= 0 free slot is not an achievement title
    }

    [Fact]
    public void A_cleared_quest_rule_counts_only_while_every_quest_it_names_is_cleared_or_confirmed()
    {
        var source = new Catalogs
        {
            Achievements =
            [
                new(1, 1, 99, new("clear quest", -1, [10], 1), []),
                // Names achievement 1, so it follows 1 rather than the cleared log.
                new(2, 1, 99, new("clear quest", -1, [1, 11], 1), []),
                new(3, 1, 99, new("level up", -1, [70], 1), []),
            ],
            Titles = [],
        };
        var rules = new AchievementRuleService(source, TestRequired.Absent<IItemCatalogSource>(), TestRequired.Absent<ICreatureRuleService>());
        AchievementProgress Done(int id) => new(id, 0, 0, 0, 0, true);

        Assert.Equal([1, 2, 3], rules.CompletedFromFacts([Done(1), Done(2), Done(3), Done(99)],
            new HashSet<int> { 10, 11 }, new HashSet<int>()).Order());
        Assert.Equal([3], rules.CompletedFromFacts([Done(1), Done(2), Done(3)],
            new HashSet<int> { 11 }, new HashSet<int>()));
        Assert.Equal([1, 2], rules.CompletedFromFacts([Done(2)],
            new HashSet<int> { 11 }, new HashSet<int> { 1, 99 }).Order());
        Assert.Empty(rules.CompletedFromFacts([], new HashSet<int> { 10 }, new HashSet<int>()));
    }

    [Fact]
    public void A_fact_reaches_the_rules_of_its_kind_and_a_kill_only_the_hunts_of_its_monster()
    {
        var source = new Catalogs
        {
            Achievements =
            [
                new(1, 1, 99, new("huntmonster", -1, [-1, -1, 100, 1], 1), []),
                new(2, 1, 99, new("hunt monster", -1, [-1, -1, -1, 1], 1), []),
                new(3, 1, 99, new("huntmonster", -1, [-1, -1, 200, 1], 1), []),
                new(4, 1, 99, new("use item", -1, [1, 7, 1], 1), []),
                new(5, 1, 99, new("condition under clear", 6, [-1, -1, 1], 1), []),
                new(6, 1, 99, new("clear quest", -1, [10], 1), []),
            ],
        };
        var rules = new AchievementRuleService(source, TestRequired.Absent<IItemCatalogSource>(), TestRequired.Absent<ICreatureRuleService>());
        CharacterGameplayFact Fact(string kind, int subject) => new(new(1), kind, subject);
        int[] Of(string kind, int subject) => rules.ContributorsOf(Fact(kind, subject)).Select(x => x.Id).ToArray();

        Assert.Equal([1, 2], Of("monster.defeated", 100));
        Assert.Equal([2, 3], Of("monster.defeated", 200));
        Assert.Equal([2], Of("monster.defeated", 300));
        Assert.Equal([4], Of("item.used", 7));
        Assert.Equal([4], Of("material.consumed", 7));
        Assert.Equal([5], Of("dungeon.cleared", 1));
        Assert.Empty(Of("quest.completed", 10));
        Assert.Empty(Of("level.changed", 80));
        // Whatever a fact counts toward is among the rules it reaches.
        foreach (var fact in new[] { Fact("monster.defeated", 100), Fact("monster.defeated", 300), Fact("item.used", 7), Fact("dungeon.cleared", 1) })
            Assert.All(rules.Catalog().Where(d => rules.Contribution(d, fact) > 0), d => Assert.Contains(d, rules.ContributorsOf(fact)));

        source.Achievements = [new(7, 1, 99, new("huntmonster", -1, [-1, -1, 300, 1], 1), [])];

        Assert.Equal([7], Of("monster.defeated", 300));
        Assert.Empty(Of("monster.defeated", 100));
    }

    private sealed class Catalogs : IAchievementDefinitionSource, ITitleBookDefinitionSource
    {
        public IReadOnlyList<AchievementDefinition> Achievements { get; set; } = [];
        public IReadOnlyList<TitleBookCategoryDefinition> Titles { get; set; } = [];
        IReadOnlyList<AchievementDefinition> IAchievementDefinitionSource.Load() => Achievements;
        IReadOnlyList<TitleBookCategoryDefinition> ITitleBookDefinitionSource.Load() => Titles;
    }
}
