using System.Collections.Immutable;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Tests.World;

[Trait("Category", "Unit")]
public sealed class AntonConquestRulesTests
{
    private static readonly AntonConquestSequenceDefinition NormalSequence = new(
        SequenceKey: 28,
        Difficulty: DungeonDifficulty.Tier2,
        ShowIndividualProcess: false,
        DungeonIds: [225, 226, 228, 229, 231],
        EntranceExceptDungeonIds: ImmutableHashSet<int>.Empty,
        RewardableDungeonIds: ImmutableHashSet<int>.Empty,
        AlwaysVisibleDungeonIds: ImmutableHashSet<int>.Empty,
        MonsterIds: [63401, 63406],
        ClearRewardGroups: []);

    private static readonly AntonConquestSequenceDefinition AwakeningSequence = new(
        SequenceKey: 41,
        Difficulty: DungeonDifficulty.Tier2,
        ShowIndividualProcess: true,
        DungeonIds: [243, 244, 245, 246, 247],
        EntranceExceptDungeonIds: [247],
        RewardableDungeonIds: [247],
        AlwaysVisibleDungeonIds: [247],
        MonsterIds: [63420, 63425],
        ClearRewardGroups:
        [
            new(915, 10157831, 0, [new(10093974, 1, 500), new(10093974, 2, 500)]),
            new(10, 10157832, 1, [new(10095702, 1, 30)]),
            new(5, 10157833, 2, [new(10001, 1, 100), new(10002, 1, 100)]),
            new(70, 10157834, 1, [new(20001, 1, 50), new(20002, 1, 50)]),
        ]);

    [Fact]
    public void Unlock_quest_applies_only_to_awakening_sequence()
    {
        Assert.Empty(AntonConquestRules.RequiredUnlockQuests(NormalSequence));
        Assert.Equal([AntonConquestRules.AwakeningUnlockQuestId],
            AntonConquestRules.RequiredUnlockQuests(AwakeningSequence));
    }

    [Fact]
    public void Prerequisites_require_all_prior_stages_in_order()
    {
        Assert.Empty(AntonConquestRules.PrerequisitesFor(NormalSequence, 225));
        Assert.Equal([225], AntonConquestRules.PrerequisitesFor(NormalSequence, 226));
        Assert.Equal([225, 226, 228, 229], AntonConquestRules.PrerequisitesFor(NormalSequence, 231));
        Assert.Equal([243, 244, 245, 246], AntonConquestRules.PrerequisitesFor(AwakeningSequence, 247));
    }

    [Fact]
    public void Normal_sync_state_advances_progress_and_permissions_with_zero_route_mask()
    {
        var fresh = AntonConquestRules.BuildSyncState(NormalSequence, new HashSet<int>());
        Assert.Equal(28, fresh.SequenceKey);
        Assert.Equal((byte)0, fresh.Progress);
        Assert.Equal(0u, fresh.RouteMask);
        Assert.Empty(fresh.Permissions);

        var afterFirst = AntonConquestRules.BuildSyncState(NormalSequence, new HashSet<int> { 225 });
        Assert.Equal((byte)1, afterFirst.Progress);
        Assert.Equal(0u, afterFirst.RouteMask);
        Assert.Equal(
            [
                new CharacterDungeonProgressState(225, 3),
                new CharacterDungeonProgressState(226, 2),
                new CharacterDungeonProgressState(228, 1),
            ],
            afterFirst.Permissions);

        var allCleared = AntonConquestRules.BuildSyncState(NormalSequence,
            new HashSet<int> { 225, 226, 228, 229, 231 });
        Assert.Equal((byte)5, allCleared.Progress);
        Assert.Equal(0u, allCleared.RouteMask);
        Assert.Equal(5, allCleared.Permissions.Count);
        Assert.All(allCleared.Permissions, entry => Assert.Equal((byte)3, entry.State));
    }

    [Fact]
    public void Awakening_sync_state_sets_route_mask_for_all_stages_in_order()
    {
        var afterOne = AntonConquestRules.BuildSyncState(AwakeningSequence, new HashSet<int> { 243 });
        Assert.Equal((byte)1, afterOne.Progress);
        Assert.Equal(0b00001u, afterOne.RouteMask);

        var afterFour = AntonConquestRules.BuildSyncState(AwakeningSequence,
            new HashSet<int> { 243, 244, 245, 246 });
        Assert.Equal((byte)4, afterFour.Progress);
        Assert.Equal(0b01111u, afterFour.RouteMask);
        Assert.Equal(new CharacterDungeonProgressState(247, 2), afterFour.Permissions.Last());

        var afterFive = AntonConquestRules.BuildSyncState(AwakeningSequence,
            new HashSet<int> { 243, 244, 245, 246, 247 });
        Assert.Equal((byte)5, afterFive.Progress);
        Assert.Equal(0b11111u, afterFive.RouteMask);
        Assert.All(afterFive.Permissions, entry => Assert.Equal((byte)3, entry.State));
    }

    [Fact]
    public void Awakening_reward_draw_is_deterministic_and_covers_all_weighted_groups()
    {
        Assert.Null(AntonConquestRules.DrawAwakeningReward(AwakeningSequence, 243, 12345UL));
        Assert.Null(AntonConquestRules.DrawAwakeningReward(NormalSequence, 231, 12345UL));

        var seed = AntonConquestRules.DeriveRewardSeed(42UL, Guid.Parse("11111111-2222-3333-4444-555555555555"), 7);
        var first = Assert.IsType<AntonAwakeningRewardDraw>(
            AntonConquestRules.DrawAwakeningReward(AwakeningSequence, 247, seed));
        var second = AntonConquestRules.DrawAwakeningReward(AwakeningSequence, 247, seed);
        Assert.Equal(first, second);

        var seenGroups = new HashSet<int>();
        for (ulong i = 0; i < 4000; i++)
        {
            var draw = Assert.IsType<AntonAwakeningRewardDraw>(
                AntonConquestRules.DrawAwakeningReward(AwakeningSequence, 247, i * 131 + 7));
            seenGroups.Add(draw.RewardGroupItemId);
            Assert.True(draw.Quantity > 0);
            Assert.Equal(41, draw.GroupKey);
            Assert.Equal(247, draw.RewardableDungeonId);
        }

        Assert.Equal([10157831, 10157832, 10157833, 10157834], seenGroups.Order().ToArray());
    }

    [Fact]
    public void Quota_validation_accepts_clear_drop_and_reward_keys_only()
    {
        var day = new DateOnly(2026, 12, 13);
        var valid = new UsageQuotaValue(1, null);

        Assert.True(AntonConquestRules.AcceptsQuota(UsageQuotaKey.AntonConquestStageClear(28, 225, day), valid));
        Assert.True(AntonConquestRules.AcceptsQuota(UsageQuotaKey.AntonConquestMonsterDrop(41, 63420, day), valid));
        Assert.True(AntonConquestRules.AcceptsQuota(UsageQuotaKey.AntonConquestReward(41, 247, day), valid));

        Assert.False(AntonConquestRules.AcceptsQuota(
            new UsageQuotaKey(UsageQuotaFamily.AntonConquest, "unknown.1", day), valid));
        Assert.False(AntonConquestRules.AcceptsQuota(
            new UsageQuotaKey(UsageQuotaFamily.AntonConquest, "clear.28.225", null), valid));
        Assert.False(AntonConquestRules.AcceptsQuota(
            UsageQuotaKey.AntonConquestStageClear(28, 225, day), new UsageQuotaValue(2, null)));
        Assert.False(AntonConquestRules.AcceptsQuota(
            UsageQuotaKey.AntonConquestStageClear(28, 225, day), new UsageQuotaValue(1, DateTimeOffset.UnixEpoch)));
    }
}
