using System.Buffers.Binary;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game.DungeonClear;
using Dfo.Server.Protocol.Game.DungeonEntry;
using Dfo.Server.Protocol.Game.DungeonSelection;
using Dfo.Server.Protocol.Game.FinishLoading;
using Dfo.Server.Protocol.Game.MonsterDeath;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.World;

public sealed class AntonStoryDungeonEntryTests
{
    [PvfFact]
    public async Task Pvf_loads_in_progress_quests_for_all_anton_story_dungeons_with_designated_tier2()
    {
        using var f = CreateArchiveFixture();
        var admissions = f.Services.GetRequiredService<IDungeonAdmissionDefinitionSource>();

        var expected = new (int DungeonId, string PathSuffix, int[] Quests)[]
        {
            (1006, "quest/investigate_the_Blacksmoke.dgn", [2494, 2495]),
            (1005, "quest/the_way_to_Strongleg.dgn", [2499]),
            (1007, "quest/trace_the_Energy.dgn", [2516]),
            (227, "Anton_Normal/Phase1/Fleet_Fire.dgn", [2498]),
            (233, "Anton_Normal/Phase2/AntonHeart.dgn", [2527]),
        };

        foreach (var (dungeonId, pathSuffix, quests) in expected)
        {
            var definition = Assert.IsType<DungeonAdmissionDefinition>(await admissions.GetAdmissionAsync(dungeonId, default));
            Assert.EndsWith(pathSuffix, definition.ArchivePath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(new byte[] { 2 }, definition.SupportedDifficulties);
            Assert.Equal(quests, definition.InProgressQuestIds);
        }

        foreach (var nonStoryId in new[] { 150, 210, 225, 243, 1500 })
        {
            var definition = Assert.IsType<DungeonAdmissionDefinition>(await admissions.GetAdmissionAsync(nonStoryId, default));
            Assert.Empty(definition.InProgressQuestIds);
        }
    }

    [PvfFact]
    public async Task Anton_story_dungeons_admit_normal_via_directed_selection_emit_normal_001C_and_advance_quests()
    {
        using var f = CreateArchiveFixture();
        SeedCharacter(f, characterId: 1, level: 85, completedQuests: [2493, 2496, 2501, 2526]);
        var dispatch = new NetworkDispatchContext(f.Connection);

        await VerifyEntryAndClearAsync(f, dispatch, dungeonId: 1006, questId: 2494, expectedMazeIndex: 0, expectClearAdvancesQuest: true);
        MarkQuestCompleted(f, 1, 2494);
        await VerifyEntryAndClearAsync(f, dispatch, dungeonId: 1006, questId: 2495, expectedMazeIndex: 1, expectClearAdvancesQuest: true);
        await VerifyEntryAndClearAsync(f, dispatch, dungeonId: 227, questId: 2498, expectedMazeIndex: 0, expectClearAdvancesQuest: true);
        MarkQuestCompleted(f, 1, 2498);
        await VerifyEntryAndClearAsync(f, dispatch, dungeonId: 233, questId: 2527, expectedMazeIndex: 0, expectClearAdvancesQuest: true);
        await VerifyEntryAndClearAsync(f, dispatch, dungeonId: 1005, questId: 2499, expectedMazeIndex: 0, expectClearAdvancesQuest: false);
        await VerifyEntryAndClearAsync(f, dispatch, dungeonId: 1007, questId: 2516, expectedMazeIndex: 0, expectClearAdvancesQuest: false);
    }

    [PvfFact]
    public async Task Anton_story_dungeons_refuse_without_active_quest_or_wrong_tier_and_non_story_dungeons_keep_strict_rules()
    {
        using var f = CreateArchiveFixture();
        SeedCharacter(f, characterId: 1, level: 85, completedQuests: [2493, 2682]);
        await GrantItemAsync(f, 3341, 10); // Magtonium for 243 so difficulty is the only refusal
        var dispatch = new NetworkDispatchContext(f.Connection);

        // 1006 without active 2494/2495: Normal(0) refused with 0x15
        await AssertSelectRefusedAsync(f, dispatch, selectionId: 1006, dungeonId: 1006, DungeonDifficulty.Normal, SelectDungeonRefusal.InvalidDungeonOrDifficulty);
        // 227 without active 2498: Normal(0) refused with 0x15
        await AssertSelectRefusedAsync(f, dispatch, selectionId: 227, dungeonId: 227, DungeonDifficulty.Normal, SelectDungeonRefusal.InvalidDungeonOrDifficulty);

        // With 2494 active, unsupported non-Normal tiers on 1006 are still refused with 0x15
        await AcceptQuestAsync(f, 2494);
        await AssertSelectRefusedAsync(f, dispatch, selectionId: 1006, dungeonId: 1006, DungeonDifficulty.Adventure, SelectDungeonRefusal.InvalidDungeonOrDifficulty);
        await AssertSelectRefusedAsync(f, dispatch, selectionId: 1006, dungeonId: 1006, DungeonDifficulty.Tier3, SelectDungeonRefusal.InvalidDungeonOrDifficulty);

        // Non-story dungeons keep their existing difficulty enforcement
        await AssertSelectRefusedAsync(f, dispatch, selectionId: 0, dungeonId: 1500, DungeonDifficulty.Normal, SelectDungeonRefusal.InvalidDungeonOrDifficulty);
        await AssertSelectRefusedAsync(f, dispatch, selectionId: 0, dungeonId: 225, DungeonDifficulty.Normal, SelectDungeonRefusal.InvalidDungeonOrDifficulty);
        await AssertSelectRefusedAsync(f, dispatch, selectionId: 0, dungeonId: 243, DungeonDifficulty.Normal, SelectDungeonRefusal.InvalidDungeonOrDifficulty);
        await AssertSelectRefusedAsync(f, dispatch, selectionId: 0, dungeonId: 3, DungeonDifficulty.Tier3, SelectDungeonRefusal.InvalidDungeonOrDifficulty);
    }

    private static async Task VerifyEntryAndClearAsync(
        ShopFixture f,
        NetworkDispatchContext dispatch,
        int dungeonId,
        int questId,
        byte expectedMazeIndex,
        bool expectClearAdvancesQuest)
    {
        await AcceptQuestAsync(f, questId);

        // Exact A21 scenario flow: open gate (0x000F=0) -> directed selection (0x000F=dungeonId) -> 0x0010(dungeonId, Normal).
        var frameStart = f.Sender.Outbound.Frames.Count;
        await f.Services.GetRequiredService<EnterSelectDungeonHandler>().HandleAsync(
            dispatch, new EnterSelectDungeonRequest(GameMessageMetadata.Empty, 0), default);
        await f.Services.GetRequiredService<EnterSelectDungeonHandler>().HandleAsync(
            dispatch, new EnterSelectDungeonRequest(GameMessageMetadata.Empty, (ushort)dungeonId), default);
        await f.Services.GetRequiredService<SelectDungeonHandler>().HandleAsync(
            dispatch, new SelectDungeonRequest(GameMessageMetadata.Empty, dungeonId, DungeonDifficulty.Normal, 0, 0), default);

        var runs = f.Services.DungeonRuns();
        var run = runs.Find(f.Session.CharacterId);
        Assert.NotNull(run);
        Assert.Equal(dungeonId, run.Layout.DungeonId);
        Assert.Equal(DungeonDifficulty.Normal, run.Difficulty);
        Assert.Equal(expectedMazeIndex, (byte)run.Layout.MazeIndex);

        var infoBody = FindNotiBody(f, 0x001C, frameStart);
        Assert.NotNull(infoBody);
        Assert.Equal(dungeonId, BinaryPrimitives.ReadInt32LittleEndian(infoBody.AsSpan(0, 4)));
        Assert.Equal((byte)DungeonDifficulty.Normal, infoBody[4]);
        Assert.Equal(expectedMazeIndex, infoBody[5]);

        if (expectClearAdvancesQuest)
        {
            await ClearCurrentRunViaHandlersAsync(f, dispatch);
            var carried = await TestGameplay.RunAsync(f.Services, async () =>
                await f.Services.GetRequiredService<ICharacterQuestLogDomainService>()
                    .LogOf(f.Session.AccountId, f.Session.CharacterId).CarriedAsync(default));
            var active = Assert.Single(carried, q => q.QuestId == questId);
            Assert.Equal(0, active.TriggerValue);
        }

        await f.Services.GetRequiredService<EplpCommandHandler>().HandleAsync(
            dispatch, new EplpCommandRequest(GameMessageMetadata.Empty, 1, 2), default);
        Assert.Null(runs.Find(f.Session.CharacterId));

        await GiveUpQuestAsync(f, questId);
    }

    private static async Task AssertSelectRefusedAsync(
        ShopFixture f,
        NetworkDispatchContext dispatch,
        int selectionId,
        int dungeonId,
        DungeonDifficulty difficulty,
        byte expectedErrorCode)
    {
        var frameStart = f.Sender.Outbound.Frames.Count;
        await f.Services.GetRequiredService<EnterSelectDungeonHandler>().HandleAsync(
            dispatch, new EnterSelectDungeonRequest(GameMessageMetadata.Empty, (ushort)selectionId), default);
        await f.Services.GetRequiredService<SelectDungeonHandler>().HandleAsync(
            dispatch, new SelectDungeonRequest(GameMessageMetadata.Empty, dungeonId, difficulty, 0, 0), default);

        Assert.Null(f.Services.DungeonRuns().Find(f.Session.CharacterId));
        var refusalBody = FindCmdBody(f, 0x0010, frameStart);
        Assert.NotNull(refusalBody);
        Assert.True(refusalBody.Length >= 3);
        Assert.Equal((byte)0, refusalBody[0]);
        Assert.Equal(expectedErrorCode, refusalBody[1]);
    }

    private static async Task AcceptQuestAsync(ShopFixture f, int questId)
    {
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            var definitions = f.Services.GetRequiredService<IQuestDefinitionDomainService>();
            var definition = Assert.IsType<QuestDefinition>(await definitions.FindAsync(questId, default));
            var scope = f.Services.GetRequiredService<DomainTransactionScope>();
            var log = f.Services.GetRequiredService<ICharacterQuestLogDomainService>()
                .LogOf(f.Session.AccountId, f.Session.CharacterId);
            await using var tx = scope.Begin();
            var taken = await log.AcceptAsync(definition, default);
            Assert.True(taken.Accepted, $"Expected quest {questId} acceptance to succeed, got {taken.Refusal}.");
            await tx.CommitAsync(default);
        });
    }

    private static async Task GiveUpQuestAsync(ShopFixture f, int questId)
    {
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            var scope = f.Services.GetRequiredService<DomainTransactionScope>();
            var log = f.Services.GetRequiredService<ICharacterQuestLogDomainService>()
                .LogOf(f.Session.AccountId, f.Session.CharacterId);
            await using var tx = scope.Begin();
            _ = await log.GiveUpAsync(questId, default);
            await tx.CommitAsync(default);
        });
    }

    private static async Task ClearCurrentRunViaHandlersAsync(ShopFixture f, NetworkDispatchContext dispatch)
    {
        var runs = f.Services.DungeonRuns();
        var moving = f.Services.GetRequiredService<MoveMapHandler>();
        var loading = f.Services.GetRequiredService<FinishLoadingHandler>();
        var killing = f.Services.GetRequiredService<MonsterDeathHandler>();
        var started = runs.Find(f.Session.CharacterId)!;
        foreach (var cell in Route(started.Layout))
        {
            if (runs.Find(f.Session.CharacterId)!.CurrentCell != cell)
                await moving.HandleAsync(dispatch, new MoveMapRequest(GameMessageMetadata.Empty, cell.X, cell.Y, 0, 0), default);
            await loading.HandleAsync(dispatch, new FinishLoadingRequest(GameMessageMetadata.Empty, 0, 0), default);
            var room = runs.Find(f.Session.CharacterId)!;
            foreach (var actor in room.CurrentCellState.Actors.Where(a => a.BlocksClear).OrderBy(a => a.Actor.IsBoss))
                await killing.HandleAsync(dispatch, new MonsterDeathRequest(GameMessageMetadata.Empty, actor.Sequence, f.Session.WireUserId), default);
        }
        Assert.True(runs.Find(f.Session.CharacterId)!.ClearOpen);
    }

    private static async Task GrantItemAsync(ShopFixture f, int itemId, int count)
    {
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            var scope = f.Services.GetRequiredService<DomainTransactionScope>();
            var delivery = f.Services.GetRequiredService<IItemDeliveryDomainService>();
            await using var tx = scope.Begin();
            await delivery.GrantToInventoryAsync(f.Session.AccountId, f.Session.CharacterId,
                [new(itemId, count)], "test", default, mailOverflow: false);
            await tx.CommitAsync(default);
        });
    }

    private static ShopFixture CreateArchiveFixture()
    {
        var f = new ShopFixture(services =>
        {
            services.AddSingleton<IDungeonExperienceProgressionPolicySource, PvfDungeonExperienceProgressionPolicySource>();
            services.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>();
            services.AddSingleton<ICharacterSkillPointDomainService, CharacterSkillPointDomainService>();
        }, useArchive: true);
        f.Services.GetRequiredService<IIndependentDropRuleService>().Initialize();
        f.Services.GetRequiredService<IExtraDropRuleService>().Initialize();
        f.Services.GetRequiredService<IMonsterDeclaredDropRuleService>().Initialize();
        f.Services.GetRequiredService<IWorldDropRuleService>().Initialize();
        return f;
    }

    private static void SeedCharacter(ShopFixture f, int characterId, int level, int[] completedQuests)
    {
        f.Sql($"""
            UPDATE characters SET level={level},exp={f.ExperienceForLevel((byte)level)} WHERE character_id={characterId};
            INSERT OR IGNORE INTO character_condition(character_id,pc_room_state) VALUES(1,0),(2,0),({characterId},0);
            INSERT OR IGNORE INTO character_pvp_record(character_id) VALUES(1),(2),({characterId});
            INSERT OR IGNORE INTO character_pvp_skill_state(character_id) VALUES(1),(2),({characterId});
            INSERT OR IGNORE INTO character_settings(character_id) VALUES(1),(2),({characterId});
            INSERT OR IGNORE INTO character_expert_job(character_id) VALUES(1),(2),({characterId});
            """);
        foreach (var questId in completedQuests)
            MarkQuestCompleted(f, characterId, questId);
    }

    private static void MarkQuestCompleted(ShopFixture f, int characterId, int questId) =>
        f.Sql($"INSERT OR REPLACE INTO character_invisible_flags(character_id,slot_index,flag_value) VALUES({characterId},{questId},1)");

    private static byte[]? FindNotiBody(ShopFixture f, ushort notiType, int startIndex)
    {
        for (var i = startIndex; i < f.Sender.Outbound.Frames.Count; i++)
        {
            var frame = f.Sender.Outbound.Frames[i];
            if (frame.Length >= 15 && frame[0] == 0
                && BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)) == notiType)
                return frame[15..];
        }
        return null;
    }

    private static byte[]? FindCmdBody(ShopFixture f, ushort cmdType, int startIndex)
    {
        for (var i = startIndex; i < f.Sender.Outbound.Frames.Count; i++)
        {
            var frame = f.Sender.Outbound.Frames[i];
            if (frame.Length >= 15 && frame[0] == 1
                && BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)) == cmdType)
                return frame[15..];
        }
        return null;
    }

    private static IEnumerable<MazeCell> Route(DungeonLayout layout)
    {
        var queue = new Queue<MazeCell[]>();
        var seen = new HashSet<MazeCell> { layout.StartCell };
        queue.Enqueue([layout.StartCell]);
        while (queue.TryDequeue(out var path))
        {
            if (path[^1] == layout.BossCell) return path;
            foreach (var cell in layout.Cells.Keys.Where(cell => layout.CanTraverse(path[^1], cell) && seen.Add(cell)))
                queue.Enqueue([.. path, cell]);
        }
        throw new InvalidOperationException("No route to boss cell.");
    }
}
