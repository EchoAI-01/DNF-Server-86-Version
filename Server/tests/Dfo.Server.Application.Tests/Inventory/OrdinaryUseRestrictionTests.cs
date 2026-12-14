using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Configuration;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Testing;

namespace Dfo.Server.Application.Tests.Inventory;

/// <summary>
/// The ordinary-use declarations that only restrict when and how often an otherwise ordinary potion
/// may be used: <c>[maximum level]</c>, <c>[total usable count]</c>, <c>[usable dungeon]</c> and
/// <c>[limit dungeon]</c>.
/// </summary>
public sealed class OrdinaryUseRestrictionTests
{
    private const int ItemId = 7440;
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 12, 0, 0, TimeSpan.FromHours(8));

    [Theory]
    [InlineData(84, ItemUsability.Allowed)]
    [InlineData(85, ItemUsability.LevelTooHigh)]
    public void Maximum_level_is_inclusive(byte level, ItemUsability expected)
    {
        var rule = ItemUseRules.Potion(0) with { MaximumLevel = 84 };

        Assert.Equal(expected, Plan(rule, Character(level, ItemUsePlace.Village), null).Status);
    }

    [Fact]
    public void Daily_limit_counts_today_and_records_the_next_use()
    {
        var rule = ItemUseRules.Potion(0) with { DailyLimit = 2 };
        var usedOnce = new ConsumableUsageRow(1, Now.AddHours(-1));

        var plan = Plan(rule, Character(60, ItemUsePlace.Village), new(null, usedOnce));

        Assert.Equal(ItemUsability.Allowed, plan.Status);
        var record = Assert.Single(plan.Effects.OfType<SetItemUsageStateEffect>());
        Assert.Equal(usedOnce, record.Expected);
        Assert.Equal(new ConsumableUsageRow(2, Now), record.Value);
    }

    [Fact]
    public void Spent_daily_limit_refuses_without_effects_and_a_new_day_restores_it()
    {
        var rule = ItemUseRules.Potion(0) with { DailyLimit = 2 };

        var spent = Plan(rule, Character(60, ItemUsePlace.Village), new(null, new(2, Now.AddHours(-1))));
        var yesterday = Plan(rule, Character(60, ItemUsePlace.Village), new(null, new(2, Now.AddDays(-1))));

        Assert.Equal(ItemUsability.DailyLimitReached, spent.Status);
        Assert.Empty(spent.Effects);
        Assert.Equal(ItemUsability.Allowed, yesterday.Status);
        Assert.Equal(new ConsumableUsageRow(1, Now), Assert.Single(yesterday.Effects.OfType<SetItemUsageStateEffect>()).Value);
    }

    [Theory]
    [InlineData(ItemUsePlace.Dungeon, 62, ItemUsability.Allowed)]
    [InlineData(ItemUsePlace.Dungeon, 1, ItemUsability.PlaceNotAllowed)]
    [InlineData(ItemUsePlace.Village, null, ItemUsability.Allowed)]
    public void Usable_dungeon_admits_only_the_listed_dungeons(ItemUsePlace place, int? dungeonId, ItemUsability expected)
    {
        var rule = ItemUseRules.Potion(0) with { UsableDungeonIds = [62, 63] };

        Assert.Equal(expected, Plan(rule, Character(60, place), new(dungeonId, null)).Status);
    }

    [Theory]
    [InlineData(200, ItemUsability.PlaceNotAllowed)]
    [InlineData(1, ItemUsability.Allowed)]
    [InlineData(null, ItemUsability.PlaceNotAllowed)]
    public void Limit_dungeon_refuses_the_listed_and_unknown_dungeons(int? dungeonId, ItemUsability expected)
    {
        var rule = ItemUseRules.Potion(0) with { ProhibitedDungeonIds = [200, 201] };

        Assert.Equal(expected, Plan(rule, Character(60, ItemUsePlace.Dungeon), new(dungeonId, null)).Status);
    }

    [Fact]
    public void A_caller_without_the_situation_cannot_settle_these_declarations()
    {
        var daily = ItemUseRules.Potion(0) with { DailyLimit = 1 };
        var dungeon = ItemUseRules.Potion(0) with { ProhibitedDungeonIds = [200] };

        Assert.Equal(ItemUsability.NotAUsableItem, Plan(daily, Character(60, ItemUsePlace.Village), null).Status);
        Assert.Equal(ItemUsability.NotAUsableItem, Plan(dungeon, Character(60, ItemUsePlace.Village), null).Status);
    }

    [Theory]
    [InlineData("[random disguise]", null)]
    [InlineData("[waste]", "[celebrate big transition]")]
    public void Disguise_selection_replays_the_seeded_model_and_duration(string type, string? action)
    {
        var rule = ItemUseRules.Potion(0) with
        {
            StackableType = type, Action = action, RootTags = [],
            DisguiseChoices = [new(new(TownDisguiseModelKind.Monster, 1), 30), new(new(TownDisguiseModelKind.Monster, 2), 90)]
        };
        var actor = Character(60, ItemUsePlace.Village);
        Assert.Equal(ItemUsability.NotAUsableItem, Plan(rule, actor, null).Status);
        foreach (var seed in Enumerable.Range(0, 16))
        {
            var expected = rule.DisguiseChoices[new Random(seed).Next(2)];
            var effect = Assert.Single(Plan(rule, actor, null, seed).Effects.OfType<StartTownDisguiseEffect>());
            Assert.Equal(expected.Appearance, effect.Appearance);
            Assert.Equal(TimeSpan.FromSeconds(expected.DurationSeconds), effect.Duration);
        }
    }

    [Fact]
    public void Potion_plan_records_the_seeded_buff_before_application()
    {
        var buff = new PotionBuffDefinition(PotionBuffKind.DungeonStats, [new(11, 30, 1), new(12, 70, 2)]);
        var rule = ItemUseRules.Potion(0) with { PotionBuff = buff, EffectDurationMilliseconds = 30000 };
        foreach (var seed in Enumerable.Range(0, 16))
        {
            var plan = Plan(rule, Character(60, ItemUsePlace.Village), null, seed);
            var effect = Assert.Single(plan.Effects.OfType<GrantPotionBuffEffect>());
            Assert.Equal(buff.Pick(new Random(seed).Next(100)).BuffId, effect.BuffId);
        }
    }

    private static ItemUseCandidate Character(byte level, ItemUsePlace place) =>
        new(level, QuestJobRequirement.Swordman, place, false);

    private static ItemUsePlan Plan(ItemUseRule rule, ItemUseCandidate character, ItemUseSituation? situation, int? seed = null)
    {
        var rules = new ItemUseEffectRuleService(new ItemUseRuleService(new FakeItemUseRules((ItemId, rule))),
            TestRequired.Absent<IStackableActionDefinitionSource>(), new DailyResetRuleService(new ResetAtSix()));
        var item = TestItemReferences.FromCore(0, StackableItemCore.Create(2, ItemId, 2) with { ExpireTime = 0 },
            ItemWorldClass.Interchangeable);
        return rules.Build(rule, new(BusinessInventorySpace.QuickSlot, 0), item, character, null, Now, situation: situation, seed: seed);
    }

    private sealed class ResetAtSix : IServerConfigService
    {
        public T GetConfig<T>(string key) => key == "Game:DailyResetTime"
            ? (T)(object)TimeSpan.FromHours(6) : throw new InvalidOperationException(key);
    }
}
