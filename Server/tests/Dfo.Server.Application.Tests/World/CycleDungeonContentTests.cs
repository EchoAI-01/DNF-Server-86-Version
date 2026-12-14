using Dfo.Server.Testing;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Quests;
using Dfo.Server.Application.Tests.Characters;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.World;
using Dfo.Server.Data.World;
using Dfo.Server.Infrastructure.Content;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.World;

public sealed class CycleDungeonContentTests
{
    [SkippableFact]
    public async Task The_observed_cycle_pair_requires_region_unlock_and_its_own_quest_prerequisite()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        using var provider = ContentArchive.CreateContentProvider();
        var quests = new QuestContentRuleService(provider.GetRequiredService<IQuestDefinitionSource>(),
            provider.GetRequiredService<IQuestParameterSource>());
        var availability = new QuestAvailabilityRuleService(quests, provider.GetRequiredService<ICreatureDefinitionSource>(),
            TestRequired.Absent<Dfo.Server.Abstractions.ExpertJobs.IExpertJobRuleService>());
        var rules = new CycleDungeonRuleService(provider.GetRequiredService<ICycleDungeonDefinitionSource>(), quests, availability);
        var eligible = new WorldContentSubject(88, 12, 0, new Dictionary<int, int> { [2228] = 1, [2211] = 1 },
            [15203], [], [], 0, 0);
        Assert.NotNull(await rules.EligibleAsync(84, 15203, eligible, default));
        Assert.Null(await rules.EligibleAsync(85, 15203, eligible, default));
        Assert.Null(await rules.EligibleAsync(84, 15203, eligible with { Level = 53 }, default));
        Assert.Null(await rules.EligibleAsync(84, 15203, eligible with { ClearedQuestFlags = new Dictionary<int, int> { [2211] = 1 } }, default));
        Assert.Null(await rules.EligibleAsync(84, 15203, eligible with { ClearedQuestFlags = new Dictionary<int, int> { [2228] = 1 } }, default));
        Assert.NotNull(await rules.EligibleAsync(84, 15203, eligible with
            { ClearedQuestFlags = new Dictionary<int, int> { [2228] = 1, [2211] = 1, [15203] = 1 } }, default));
    }

    [SkippableFact]
    public async Task Kohle_power_station_cycle_quest_14839_moves_from_map43008_to_map43010_with_group_zero_and_group_one_drops()
    {
        Skip.IfNot(ContentArchive.Available, ContentArchive.SkipReason);
        await using var fixture = new LearningFixture(useArchive: true, configure: services =>
            services.AddSingleton(new PvfContentOptions { ArchivePath = ContentArchive.Path }));
        await fixture.SeedAsync();
        fixture.Services.GetRequiredService<IIndependentDropRuleService>().Initialize();
        fixture.Services.GetRequiredService<IExtraDropRuleService>().Initialize();
        fixture.Services.GetRequiredService<IMonsterDeclaredDropRuleService>().Initialize();
        fixture.Services.GetRequiredService<IWorldDropRuleService>().Initialize();

        await TestGameplay.RunAsync(fixture.Services, async () =>
        {
            var runs = fixture.Services.DungeonRuns();
            var visits = fixture.Services.GetRequiredService<IDungeonVisitDomainService>();
            var deaths = fixture.Services.GetRequiredService<IMonsterDeathDomainService>();
            var roomDrops = fixture.Services.GetRequiredService<IDungeonRoomDropSource>();
            var objectDrops = fixture.Services.GetRequiredService<IObjectDropRuleService>();
            var character = fixture.Session.CharacterId;

            async Task KillRoomAsync()
            {
                while (runs.Find(character)!.CurrentCellState.Actors.FirstOrDefault(actor => actor.BlocksClear && !actor.IsDead) is { } actor)
                {
                    var current = runs.Find(character)!;
                    var request = new MonsterDeathSettlementRequest(
                        fixture.Session, [fixture.Session], current.RunId, current.RoomVersion, actor.Sequence);
                    await using var tx = fixture.Scope.Begin();
                    var settled = await TestEffectFootprints.Run(
                        request.Participants, cap => deaths.SettleAsync(request, cap, default));
                    Assert.Single(settled.Participants);
                    await tx.CommitAsync(default);
                }
            }

            async Task<DungeonMoveAttempt> MoveAsync(MazeCell target)
            {
                await using var tx = fixture.Scope.Begin();
                var moved = await visits.TryMoveAsync(character, runs.Find(character)!, target, default);
                await tx.CommitAsync(default);
                return moved;
            }

            var facts = new DungeonEntryFacts(
                DungeonDifficulty.Normal, [14839], [], DungeonEntryIntent.Cycle(101, 14839));
            DungeonEntryAttempt entered;
            await using (var tx = fixture.Scope.Begin())
            {
                entered = await visits.TryEnterPartyAsync(
                    [new(fixture.Session.AccountId, character, 0, true)], 101, facts, default);
                await tx.CommitAsync(default);
            }

            var entry = Assert.IsType<DungeonPartyEntry>(entered.Entry);
            var runId = entry.Visits[character].Run.RunId;
            Assert.Equal(7, entry.Layout.MazeIndex);
            Assert.Equal(new MazeCell(2, 1), entry.Layout.StartCell);
            Assert.Equal(43008, entry.Layout.StartRoomMapId);

            Assert.NotNull(runs.TryMarkParticipantReady(character, runId, 0));
            await KillRoomAsync();

            var to43009 = await MoveAsync(new MazeCell(3, 1));
            var visit43009 = Assert.IsType<DungeonRoomVisit>(to43009.Visit);
            Assert.Equal(43009, visit43009.Run.CurrentRoomMapId);
            Assert.NotNull(runs.TryMarkParticipantReady(character, visit43009.Run.RunId, visit43009.Run.RoomVersion));
            await KillRoomAsync();

            var to43010 = await MoveAsync(new MazeCell(3, 0));
            var visit43010 = Assert.IsType<DungeonRoomVisit>(to43010.Visit);
            Assert.Equal(43010, visit43010.Run.CurrentRoomMapId);

            var cell43010 = visit43010.Run.CurrentCellState;
            Assert.Equal(5, cell43010.Objects.Count(obj =>
                obj.Object.Id.Section == DungeonObjectSection.SpecialPassive && obj.Object.Code == 11230));
            Assert.Contains(cell43010.Objects, obj =>
                obj.Object.Id == new DungeonObjectId(DungeonObjectSection.SpecialPassive, 5) && obj.Object.Code == 49012);

            var definitions = await roomDrops.GetAsync(101, 43010, default);
            Assert.Equal(6, definitions.Count);
            Assert.All(definitions.Where(drop => drop.ObjectIndex < 5), drop =>
            {
                Assert.Equal(11230, drop.ObjectCode);
                Assert.Equal(1, drop.SpecificAttempts);
                var groupZero = Assert.Single(drop.Entries);
                Assert.Equal(3341, groupZero.ItemId);
                Assert.Equal(1500, groupZero.Weight);
            });
            var objectFive = Assert.Single(definitions, drop => drop.ObjectIndex == 5);
            Assert.Equal(49012, objectFive.ObjectCode);
            Assert.Equal(3, objectFive.SpecificAttempts);
            var groupOne = Assert.Single(objectFive.Entries);
            Assert.Equal(3339, groupOne.ItemId);
            Assert.Equal(3000, groupOne.Weight);

            var drawnItemIds = new HashSet<int>();
            for (var seed = 1; seed <= 32 && drawnItemIds.Count < 2; seed++)
            {
                var context = new DungeonCellCreationContext(
                    runId, entry.Layout with { Seed = seed }, new MazeCell(3, 0), 43010, 0,
                    DateTimeOffset.UnixEpoch, []);
                foreach (var drop in objectDrops.Draw(definitions, context))
                    drawnItemIds.Add(drop.ItemId);
            }
            Assert.Contains(3341, drawnItemIds);
            Assert.Contains(3339, drawnItemIds);
        });
    }
}
