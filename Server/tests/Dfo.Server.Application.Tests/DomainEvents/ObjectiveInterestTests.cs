using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.DomainEvents;
using Dfo.Server.Application.Quests;
using Dfo.Server.Application.Tests.Characters;
using Dfo.Server.Application.Tests.Quests;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.DomainEvents;

public sealed class ObjectiveInterestTests
{
    private sealed class Catalog : IAchievementDefinitionSource, IQuestContentRuleService, IContentReadiness
    {
        public bool IsLoaded { get; set; } = true;
        public IReadOnlyList<AchievementDefinition> Load() => IsLoaded ?
        [
            new(9001, 1, 99, new("huntmonster", -1, [145, 2, 201, 3], 1), []),
            new(9002, 1, 99, new("hunt monster", -1, [-1, -1, 202, 3], 1), []),
            new(9003, 1, 99, new("seeking", -1, [501, 10, 502, 2], 1), [])
        ] : throw new InvalidOperationException("Cold catalog must not be opened by publication.");

        public QuestDefinition Hunt { get; } = new OrdinaryQuestEffectTests.Rules().Quest with
        {
            Grade = QuestGrade.Challenge, ObjectiveTypeCode = "hunt monster", ObjectiveArguments = [145, 2, 201, 3]
        };
        public QuestDefinition Collection(int id) => Hunt with
        {
            QuestId = id, ObjectiveTypeCode = "seeking", SeekingItems = [new(id - 1699, 2)]
        };
        public ValueTask<IReadOnlyList<QuestDefinition>> AllAsync(CancellationToken ct) => IsLoaded
            ? ValueTask.FromResult<IReadOnlyList<QuestDefinition>>([Hunt,
                Collection(2100), Collection(2101)])
            : throw new InvalidOperationException("Cold quests must not be opened by publication.");
        public ValueTask<QuestDefinition?> FindAsync(int id, CancellationToken ct) =>
            ValueTask.FromResult(id == Hunt.QuestId ? Hunt : id is 2100 or 2101 ? Collection(id) : null);
        public ValueTask<IReadOnlyList<TrainingQuestAvailability>> TrainingAvailabilityAsync(CancellationToken ct) =>
            throw new NotSupportedException();
        public QuestParameters Parameters() => throw new NotSupportedException();
    }

    private static LearningFixture Fixture(Catalog catalog) => new(configure: s =>
    {
        s.AddSingleton<IAchievementDefinitionSource>(catalog);
        s.AddSingleton<IQuestContentRuleService>(catalog);
    });

    private static async Task Publish<T>(LearningFixture f, T payload, bool commit = true) where T : class, IDomainEvent
    {
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<IEventService>().EnqueueAsync(payload);
            if (commit) await tx.CommitAsync(default);
        });
    }

    private static int Sent(LearningFixture f, string subscriber) =>
        f.Scalar($"SELECT COUNT(*) FROM domain_event_deliveries WHERE subscriber_id='{subscriber}'");

    [Fact]
    public async Task Daily_collection_uses_only_committed_current_targets_and_preserves_other_subscriptions()
    {
        await using var f = Fixture(new Catalog());
        await f.SeedAsync();
        const string daily = "quest.daily-challenge-collection";
        var bag = new InventoryContentsChanged(ContainerId.ForCharacter(new(71), InventoryContainerType.Main));
        var change = bag with { ChangedItemIds = [401] };
        var period = f.Services.GetRequiredService<IDailyResetRuleService>()
            .PeriodStart(f.Services.GetRequiredService<TimeProvider>().GetUtcNow()).UtcTicks;
        async Task Assign(long day, bool commit)
        {
            await TestGameplay.RunAsync(f.Services, async () =>
            {
                await using var tx = f.Scope.Begin();
                await f.Services.GetRequiredService<IDailyChallengeStore>().ReplaceAsync(new(71), day,
                    [new(4, 1, [new(2101, 2)])], default);
                await f.Services.GetRequiredService<IEventService>().EnqueueAsync(change);
                if (commit) await tx.CommitAsync(default);
            });
        }
        var before = Sent(f, daily);
        await Assign(period, false);
        await Publish(f, change);
        await Assign(period - TimeSpan.TicksPerDay, true);
        Assert.Equal(before + 2, Sent(f, daily));
        var ordinary = Sent(f, "quest.inventory");
        await Assign(period, true);
        await Publish(f, change);
        Assert.Equal(ordinary + 2, Sent(f, "quest.inventory"));
        Assert.Equal(before + 2, Sent(f, daily));
        // Removing a held item can reopen a completed collection.
        f.Sql("UPDATE character_daily_challenge_entries SET value_b=0 WHERE character_id=71");
        await Publish(f, bag with { ChangedItemIds = [401, 402] });
        await Publish(f, bag);
        await Publish(f, new InventoryContentsChanged(ContainerId.ForAccount(new(1), InventoryContainerType.SharedMaterial))
            { ChangedItemIds = [401] });
        Assert.Equal(before + 5, Sent(f, daily));
    }

    [Fact]
    public async Task Material_ids_narrow_new_deliveries_but_keep_unknown_and_shared_changes()
    {
        var catalog = new Catalog();
        await using var f = Fixture(catalog);
        await f.SeedAsync();
        var bag = new InventoryContentsChanged(ContainerId.ForCharacter(new(71), InventoryContainerType.Main));
        var shared = new InventoryContentsChanged(ContainerId.ForAccount(new(1), InventoryContainerType.SharedMaterial));
        var initial = Sent(f, "achievement.inventory");
        var seeking = Sent(f, "quest.inventory");
        var daily = Sent(f, "quest.daily-challenge-collection");
        var facts = f.Scalar("SELECT COUNT(*) FROM domain_events");
        await Publish(f, bag with { ChangedItemIds = [99] });
        Assert.Equal(facts + 1, f.Scalar("SELECT COUNT(*) FROM domain_events"));
        Assert.Equal(initial, Sent(f, "achievement.inventory"));
        Assert.Equal(seeking, Sent(f, "quest.inventory"));
        await Publish(f, shared with { ChangedItemIds = [99, 502] });
        Assert.Equal(initial + 1, Sent(f, "achievement.inventory"));
        Assert.Equal(seeking, Sent(f, "quest.inventory"));
        await Publish(f, bag with { ChangedItemIds = [401] });
        Assert.Equal(seeking + 1, Sent(f, "quest.inventory"));
        Assert.Equal(daily + 1, Sent(f, "quest.daily-challenge-collection"));
        await Publish(f, shared);
        Assert.Equal(initial + 2, Sent(f, "achievement.inventory"));
        Assert.Equal(seeking + 2, Sent(f, "quest.inventory"));
        Assert.Equal(daily + 2, Sent(f, "quest.daily-challenge-collection"));
        await Publish(f, bag with { ChangedItemIds = [401, 501] }, commit: false);
        Assert.Equal(initial + 2, Sent(f, "achievement.inventory"));
        Assert.Equal(seeking + 2, Sent(f, "quest.inventory"));
    }

    [Fact]
    public async Task Unloaded_catalog_does_not_move_a_load_failure_to_the_publisher()
    {
        var catalog = new Catalog { IsLoaded = false };
        await using var f = Fixture(catalog);
        await f.SeedAsync();
        var bag = new InventoryContentsChanged(ContainerId.ForCharacter(new(71), InventoryContainerType.Main))
            { ChangedItemIds = [99] };
        var initial = Sent(f, "achievement.inventory");
        await Publish(f, bag);
        await Publish(f, new MonsterDefeated(new(71), 101, 0, 144, 0));
        Assert.Equal(initial + 1, Sent(f, "achievement.inventory"));
        Assert.Equal(1, Sent(f, "achievement.monster"));
        Assert.Equal(1, Sent(f, "quest.daily-challenge-kill"));
        catalog.IsLoaded = true;
        await Publish(f, bag);
        Assert.Equal(initial + 1, Sent(f, "achievement.inventory"));
    }

    [Fact]
    public async Task Kill_checks_period_assignment_difficulty_and_wildcards_without_discarding_stored_deliveries()
    {
        var catalog = new Catalog();
        await using var f = Fixture(catalog);
        await f.SeedAsync();
        var kill = new MonsterDefeated(new(71), 201, 0, 145, 2);
        var period = f.Services.GetRequiredService<IDailyResetRuleService>()
            .PeriodStart(f.Services.GetRequiredService<TimeProvider>().GetUtcNow()).UtcTicks;
        const string daily = "quest.daily-challenge-kill";
        const string achievement = "achievement.monster";
        await Publish(f, kill with { MonsterId = 99 });
        Assert.Equal(1, Sent(f, daily));
        Assert.Equal(0, Sent(f, achievement));
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<IDailyChallengeStore>().ReplaceAsync(new(71), period,
                [new(0, 1, [new(catalog.Hunt.QuestId, 3)])], default);
            await tx.CommitAsync(default);
        });
        await Publish(f, kill with { Difficulty = 1 });
        await Publish(f, kill with { DungeonId = 144 });
        Assert.Equal(1, Sent(f, daily));
        Assert.Equal(0, Sent(f, achievement));
        await Publish(f, kill);
        await Publish(f, kill with { MonsterId = 202, Difficulty = 0, DungeonId = 144 });
        Assert.Equal(2, Sent(f, daily));
        Assert.Equal(2, Sent(f, achievement));
        f.Sql("UPDATE character_daily_challenge_entries SET value_b=0 WHERE character_id=71");
        await Publish(f, kill);
        Assert.Equal(2, Sent(f, daily));
        Assert.Equal(3, Sent(f, achievement));
        f.Sql($"UPDATE character_daily_challenge_periods SET period_start_utc_ticks={period - TimeSpan.TicksPerDay} WHERE character_id=71");
        await Publish(f, kill);
        Assert.Equal(3, Sent(f, daily));
    }

    [Fact]
    public async Task A_saved_delivery_survives_index_activation_and_a_matching_hunt_advances_only_once()
    {
        var catalog = new Catalog { IsLoaded = false };
        await using var f = Fixture(catalog);
        await f.SeedAsync();
        var kill = new MonsterDefeated(new(71), 201, 0, 145, 2);
        await Publish(f, kill with { MonsterId = 99 });
        catalog.IsLoaded = true;
        await Publish(f, kill);
        var dispatcher = f.Services.GetRequiredService<DomainEventDispatcher>();
        const string id = "achievement.monster";
        Assert.Equal(2, await dispatcher.DrainOnceAsync(id));
        Assert.Equal(2, f.Scalar("SELECT COUNT(*) FROM achievement_consumed_facts WHERE character_id=71"));
        const string remaining = "SELECT p1 FROM character_achievement_complete WHERE character_id=71 AND achievement_id=9001";
        Assert.Equal(2, f.Scalar(remaining));
        f.Sql("UPDATE domain_event_deliveries SET state=0 WHERE subscriber_id='achievement.monster'");
        Assert.Equal(2, await dispatcher.DrainOnceAsync(id));
        Assert.Equal(2, f.Scalar(remaining));
    }

    [Fact]
    public void Recommended_dungeons_rank_selectors_and_otherverse_remain_candidates()
    {
        var hunt = new Catalog().Hunt;
        var kill = new MonsterDefeated(new(71), 201, (int)MonsterRank.Boss, 145, 2);
        Assert.True(DailyChallengeRuleService.CouldMatchKill(hunt with { ObjectiveArguments = [-3, 0, -3, 3] }, kill));
        Assert.False(DailyChallengeRuleService.CouldMatchKill(hunt with { ObjectiveArguments = [-1, 0, -4, 3] }, kill));
        var other = hunt with { QuestId = 14743, ObjectiveArguments = [-2, 13, -1, -11, 15] };
        Assert.True(DailyChallengeRuleService.CouldMatchKill(other, kill with { DungeonId = 62 }));
        Assert.False(DailyChallengeRuleService.CouldMatchKill(other, kill));
    }
}
