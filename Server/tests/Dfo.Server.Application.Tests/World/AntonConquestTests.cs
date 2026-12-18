using System.Buffers.Binary;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Configuration;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Parties;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Users;
using Dfo.Server.Application.Tests.Characters;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Parties;
using Dfo.Server.Data.World;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.AntonConquest;
using Dfo.Server.Protocol.Game.DungeonClear;
using Dfo.Server.Protocol.Game.DungeonEntry;
using Dfo.Server.Protocol.Game.DungeonSelection;
using Dfo.Server.Protocol.Game.FinishLoading;
using Dfo.Server.Protocol.Game.MonsterDeath;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.World;

public sealed class AntonConquestTests
{
    private const int MagtoniumItemId = 3341;
    private static readonly DateTimeOffset BeforeReset = new(2026, 12, 13, 21, 55, 0, TimeSpan.Zero); // 05:55 UTC+8

    [PvfFact]
    public void Pvf_catalog_loads_normal_and_awakening_sequences_and_reward_pools()
    {
        using var f = CreateArchiveFixture();
        var catalog = f.Services.GetRequiredService<IAntonConquestContentSource>().Read();

        var normal = Assert.Single(catalog.Sequences, s => s.SequenceKey == 28);
        Assert.Equal(DungeonDifficulty.Tier2, normal.Difficulty);
        Assert.False(normal.ShowIndividualProcess);
        Assert.Equal([225, 226, 228, 229, 231], normal.DungeonIds.ToArray());
        Assert.Equal(21, normal.MonsterIds.Count);
        Assert.Empty(normal.ClearRewardGroups);

        var awakening = Assert.Single(catalog.Sequences, s => s.SequenceKey == 41);
        Assert.Equal(DungeonDifficulty.Tier2, awakening.Difficulty);
        Assert.True(awakening.ShowIndividualProcess);
        Assert.Equal([243, 244, 245, 246, 247], awakening.DungeonIds.ToArray());
        Assert.Equal(19, awakening.MonsterIds.Count);
        Assert.Equal([247], awakening.EntranceExceptDungeonIds.ToArray());
        Assert.Equal([247], awakening.RewardableDungeonIds.ToArray());
        Assert.Equal([247], awakening.AlwaysVisibleDungeonIds.ToArray());
        Assert.Equal([10157831, 10157832, 10157833, 10157834],
            awakening.ClearRewardGroups.Select(g => g.RewardGroupItemId).ToArray());
        Assert.Equal([915, 10, 5, 70], awakening.ClearRewardGroups.Select(g => g.Weight).ToArray());
        Assert.Equal(new byte[] { 0, 1, 2, 1 }, awakening.ClearRewardGroups.Select(g => g.CardState).ToArray());
        Assert.All(awakening.ClearRewardGroups, group => Assert.NotEmpty(group.Entries));
    }

    [PvfFact]
    public async Task Anton_refresh_does_not_send_sequences_in_town_or_unrelated_selection()
    {
        using var f = CreateArchiveFixture();
        SeedCharacter(f, 1, 85, []);
        using var refresh = ActivatorUtilities.CreateInstance<SelectedSessionRefreshService>(f.Services,
            new SelectedSessionRefreshTopics([SelectedSessionRefreshTopic.AntonConquest]));
        await refresh.RefreshAsync(default);
        Assert.Equal(-1, FindFrameIndex(f, 0x025B));
        f.Clock.Advance(TimeSpan.FromDays(1));
        await refresh.RefreshAsync(default);
        Assert.Equal(-1, FindFrameIndex(f, 0x025B));

        // A real dungeon gate for a different world map must not receive Anton's sequences.
        var town = await f.Services.GetRequiredService<ITownDefinitionSource>().GetAsync(2, default);
        Assert.Equal(TownAreaKind.DungeonGate, town?.AreaAt(68)?.Kind);
        TestGameplay.Run(f.Services, () => Assert.NotNull(f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>()
            .CrossInto(f.Session, new TownAreaKey(1, 2, 68), 1110, 220, true)));
        await OpenSelectionAsync(f);
        Assert.True(FindFrameIndex(f, 0x001B) >= 0);
        f.Clock.Advance(TimeSpan.FromDays(1));
        await refresh.RefreshAsync(default);
        Assert.Equal(-1, FindFrameIndex(f, 0x025B));
    }

    [PvfFact]
    public async Task Anton_gate_restores_both_sequences_before_selection_and_refreshes_only_on_rollover()
    {
        using var f = CreateArchiveFixture();
        SeedCharacter(f, 1, 85, [2682]);
        var day = f.Services.GetRequiredService<IDailyResetRuleService>().PeriodDay(f.Clock.GetUtcNow());
        await SeedStageClearsAsync(f.Services, f.Session.CharacterId, 41, [243], day);
        TestGameplay.Run(f.Services, () => Assert.NotNull(f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>()
            .CrossInto(f.Session, new TownAreaKey(1, 20, 2), 10, 10, true)));
        await OpenSelectionAsync(f);
        var selection = FindFrameIndex(f, 0x001B);
        Assert.True(selection >= 0);
        Assert.Equal(new[] { (28, 0, 0u), (41, 1, 1u) }, Sequences(f, 0, selection));

        using var refresh = ActivatorUtilities.CreateInstance<SelectedSessionRefreshService>(f.Services,
            new SelectedSessionRefreshTopics([SelectedSessionRefreshTopic.AntonConquest]));
        await refresh.RefreshAsync(default);
        Assert.Equal(-1, FindFrameIndex(f, 0x025B, selection));
        f.Clock.Advance(TimeSpan.FromDays(1));
        await refresh.RefreshAsync(default);
        await refresh.RefreshAsync(default);
        Assert.Equal(new[] { (28, 0, 0u), (41, 0, 0u) }, Sequences(f, selection, f.Sender.Outbound.Frames.Count));

        await f.Services.GetRequiredService<BackToVillageHandler>().HandleAsync(
            new NetworkDispatchContext(f.Connection), new BackToVillageRequest(GameMessageMetadata.Empty), default);
        Assert.NotNull(f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>().StandingOf(f.Session));
        var returned = f.Sender.Outbound.Frames.Count;
        f.Clock.Advance(TimeSpan.FromDays(1));
        await refresh.RefreshAsync(default);
        Assert.Equal(-1, FindFrameIndex(f, 0x025B, returned));
    }

    private static async Task OpenSelectionAsync(ShopFixture f) =>
        await f.Services.GetRequiredService<EnterSelectDungeonHandler>().HandleAsync(
            new NetworkDispatchContext(f.Connection), new EnterSelectDungeonRequest(GameMessageMetadata.Empty, 0), default);

    private static IEnumerable<(int Key, int Progress, uint Mask)> Sequences(ShopFixture f, int start, int end)
    {
        for (var i = FindFrameIndex(f, 0x025B, start); i >= 0 && i < end; i = FindFrameIndex(f, 0x025B, i + 1))
        {
            var frame = f.Sender.Outbound.Frames[i];
            yield return (BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(15)), frame[19],
                BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(20)));
        }
    }

    [PvfFact]
    public async Task Normal_anton_enforces_sequence_order_projects_0x035D_and_resets_at_0600()
    {
        using var f = CreateArchiveFixture();
        SeedCharacter(f, characterId: 1, level: 85, completedQuests: []);
        var services = f.Services;
        var dispatch = new NetworkDispatchContext(f.Connection);
        var runs = services.DungeonRuns();

        await QuerySequentialAsync(f, 28);
        var initial25B = LastFrameBody(f, 0x025B);
        Assert.Equal(28u, BinaryPrimitives.ReadUInt32LittleEndian(initial25B.AsSpan(0, 4)));
        Assert.Equal((byte)0, initial25B[4]);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(initial25B.AsSpan(5, 4)));

        var skip = await EnterAsync(services, f.Session, 226, DungeonDifficulty.Tier2);
        Assert.Equal(DungeonEntryFailure.MissingOrdinaryMapOpening, skip.Failure);

        var wrongDiff = await EnterAsync(services, f.Session, 225, DungeonDifficulty.Normal);
        Assert.Equal(DungeonEntryFailure.DifficultyNotUnlocked, wrongDiff.Failure);

        var entered225 = await EnterViaHandlersAsync(f, dispatch, 225, DungeonDifficulty.Tier2);
        Assert.NotNull(entered225);
        Assert.Equal(DungeonRunKind.AntonConquest, entered225.Layout.Mode.Kind);

        await ClearCurrentRunViaHandlersAsync(f, dispatch);
        await LeaveRunAsync(f, dispatch);
        Assert.Null(runs.Find(f.Session.CharacterId));

        var frameStart = f.Sender.Outbound.Frames.Count;
        await QuerySequentialAsync(f, 28);
        var permIdx = FindFrameIndex(f, 0x0005, frameStart);
        var seqIdx = FindFrameIndex(f, 0x025B, frameStart);
        Assert.True(permIdx >= 0 && seqIdx > permIdx, "Expected NOTI 0x0005 before NOTI 0x025B.");
        var after25B = LastFrameBody(f, 0x025B);
        Assert.Equal(28u, BinaryPrimitives.ReadUInt32LittleEndian(after25B.AsSpan(0, 4)));
        Assert.Equal((byte)1, after25B[4]);
        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(after25B.AsSpan(5, 4)));

        var entered226 = await EnterViaHandlersAsync(f, dispatch, 226, DungeonDifficulty.Tier2);
        Assert.NotNull(entered226);
        await LeaveRunAsync(f, dispatch);

        // Advance past next 06:00 (UTC+8).
        f.Clock.Advance(TimeSpan.FromDays(1));
        await QuerySequentialAsync(f, 28);
        var reset25B = LastFrameBody(f, 0x025B);
        Assert.Equal((byte)0, reset25B[4]);
        var blockedAgain = await EnterAsync(services, f.Session, 226, DungeonDifficulty.Tier2);
        Assert.Equal(DungeonEntryFailure.MissingOrdinaryMapOpening, blockedAgain.Failure);
    }

    [PvfFact]
    public async Task Awakening_anton_checks_quest_2682_magtonium_5_and_party_progress()
    {
        using var f = CreateArchiveFixture();
        SeedCharacter(f, characterId: 1, level: 85, completedQuests: []);
        var services = f.Services;

        // Missing unlock quest 2682.
        await GrantItemAsync(f, f.Session, MagtoniumItemId, 4);
        var noQuest = await EnterAsync(services, f.Session, 243, DungeonDifficulty.Tier2);
        Assert.Equal(DungeonEntryFailure.MissingPrerequisite, noQuest.Failure);

        // Complete quest 2682, still only 4 Magtonium -> rejected for missing required item.
        SeedCompletedQuest(f, characterId: 1, 2682);
        var lowMat = await EnterAsync(services, f.Session, 243, DungeonDifficulty.Tier2);
        Assert.Equal(DungeonEntryFailure.MissingRequiredItem, lowMat.Failure);

        // Grant 1 more Magtonium (total 5) -> enters 243 and consumes 5.
        await GrantItemAsync(f, f.Session, MagtoniumItemId, 1);
        var dispatch = new NetworkDispatchContext(f.Connection);
        var entered243 = await EnterViaHandlersAsync(f, dispatch, 243, DungeonDifficulty.Tier2);
        Assert.NotNull(entered243);
        Assert.Equal(0, f.Count(MagtoniumItemId));

        await ClearCurrentRunViaHandlersAsync(f, dispatch);
        await LeaveRunAsync(f, dispatch);

        // Attempting 247 before clearing 244..246 is refused.
        await GrantItemAsync(f, f.Session, MagtoniumItemId, 10);
        var skip247 = await EnterAsync(services, f.Session, 247, DungeonDifficulty.Tier2);
        Assert.Equal(DungeonEntryFailure.MissingOrdinaryMapOpening, skip247.Failure);

        // 2-player party: leader cleared 243, peer did NOT clear 243 -> entering 244 blocked on slot 1.
        var (peer, _) = AddOnlineCharacter(f, accountId: 2, characterId: 3, name: "antonpeer", level: 85, completedQuests: [2682]);
        await GrantItemAsync(f, peer, MagtoniumItemId, 10);
        FormParty(services, f.Session, peer);

        var party244 = await EnterPartyAsync(services, [f.Session, peer], 244, DungeonDifficulty.Tier2);
        Assert.Equal(DungeonEntryFailure.MissingOrdinaryMapOpening, party244.Failure);
        Assert.Equal((byte)1, party244.BlockedSlot);
    }

    [PvfFact]
    public async Task Daily_monster_drop_cap_applies_once_per_character_per_day_and_resets_at_0600()
    {
        using var f = CreateArchiveFixture();
        SeedCharacter(f, characterId: 1, level: 85, completedQuests: []);
        var services = f.Services;
        var antonRules = services.GetRequiredService<IAntonConquestRuleService>();
        var runs = services.DungeonRuns();
        var dispatch = new NetworkDispatchContext(f.Connection);

        var firstRunDrops = await EnterAndKillFirstLimitedMonsterAsync(f, dispatch, 225, antonRules, runs);
        Assert.True(firstRunDrops.FoundLimitedMonster, "Dungeon 225 should contain at least one [monster index check] monster.");
        Assert.True(firstRunDrops.DroppedCount > 0, "First daily kill of an Anton Conquest elite/boss should drop personal independent loot.");

        await LeaveRunAsync(f, dispatch);

        // Second run on the same game day: same monster must NOT generate independent drops again.
        var secondRunDrops = await EnterAndKillFirstLimitedMonsterAsync(f, dispatch, 225, antonRules, runs,
            targetMonsterCode: firstRunDrops.MonsterCode);
        Assert.True(secondRunDrops.FoundLimitedMonster);
        Assert.Equal(0, secondRunDrops.DroppedCount);

        await LeaveRunAsync(f, dispatch);

        // Advance past 06:00 next day: independent drop works again.
        f.Clock.Advance(TimeSpan.FromDays(1));
        var nextDayDrops = await EnterAndKillFirstLimitedMonsterAsync(f, dispatch, 225, antonRules, runs,
            targetMonsterCode: firstRunDrops.MonsterCode);
        Assert.True(nextDayDrops.FoundLimitedMonster);
        Assert.True(nextDayDrops.DroppedCount > 0, "After 06:00 daily reset, the monster should drop again.");
    }

    [PvfFact]
    public async Task Awakening_247_grants_once_per_entry_day_projects_0x0319_and_0x00FF_and_handles_party_and_mail_overflow()
    {
        using var f = CreateArchiveFixture();
        f.Clock.Advance(BeforeReset - f.Clock.GetUtcNow());
        SeedCharacter(f, characterId: 1, level: 85, completedQuests: [2682]);
        var services = f.Services;
        var daily = services.GetRequiredService<IDailyResetRuleService>();
        var quotas = services.GetRequiredService<IUsageQuotaDomainService>();
        var entryDay = daily.PeriodDay(f.Clock.GetUtcNow());

        // Mark 243..246 cleared on entryDay.
        await SeedStageClearsAsync(services, new CharacterId(1), 41, [243, 244, 245, 246], entryDay);
        await GrantItemAsync(f, f.Session, MagtoniumItemId, 20);

        // Enter 247 at 05:55 UTC+8, then cross 06:00 mid-run.
        var dispatch = new NetworkDispatchContext(f.Connection);
        var entered = await EnterViaHandlersAsync(f, dispatch, 247, DungeonDifficulty.Tier2);
        Assert.NotNull(entered);
        f.Clock.Advance(TimeSpan.FromMinutes(10)); // 06:05 UTC+8 (next business day)
        var afterResetDay = daily.PeriodDay(f.Clock.GetUtcNow());
        Assert.NotEqual(entryDay, afterResetDay);

        await ClearCurrentRunViaHandlersAsync(f, dispatch);
        await services.GetRequiredService<SetPlayResultHandler>().HandleAsync(dispatch,
            new SetPlayResultRequest(GameMessageMetadata.Empty, 90), default);

        var frameStart = f.Sender.Outbound.Frames.Count;
        await SendRawAsync(f, 0x0045, []); // open card layout
        await SendRawAsync(f, 0x0047, [0, 0]); // flip free card 0 -> triggers 0x0319 + 0x00FF

        var idx319 = FindFrameIndex(f, 0x0319, frameStart);
        var idx0FF = FindFrameIndex(f, 0x00FF, frameStart);
        Assert.True(idx319 >= 0, "Expected NOTI 0x0319 after free card reveal on Awakening 247.");
        Assert.True(idx0FF > idx319, "Expected NOTI 0x00FF right after NOTI 0x0319.");

        var body319 = LastFrameBody(f, 0x0319);
        Assert.Equal(4 + 15, body319.Length);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(body319.AsSpan(0, 4)));
        Assert.Equal(f.Session.WireUserId, BinaryPrimitives.ReadUInt16LittleEndian(body319.AsSpan(4, 2)));
        var rewardedItemId = (int)BinaryPrimitives.ReadUInt32LittleEndian(body319.AsSpan(11, 4));
        var rewardedQty = (int)BinaryPrimitives.ReadUInt32LittleEndian(body319.AsSpan(15, 4));
        Assert.True(rewardedItemId > 0 && rewardedQty > 0);
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, LastFrameBody(f, 0x00FF));

        // Verify item landed in inventory and quotas belong to entryDay (NOT afterResetDay).
        Assert.True(f.Count(rewardedItemId) >= rewardedQty);
        Assert.NotNull(await quotas.ReadAsync(f.Session.CharacterId,
            UsageQuotaKey.AntonConquestStageClear(41, 247, entryDay), default));
        Assert.NotNull(await quotas.ReadAsync(f.Session.CharacterId,
            UsageQuotaKey.AntonConquestReward(41, 247, entryDay), default));
        Assert.Null(await quotas.ReadAsync(f.Session.CharacterId,
            UsageQuotaKey.AntonConquestStageClear(41, 247, afterResetDay), default));
        Assert.Null(await quotas.ReadAsync(f.Session.CharacterId,
            UsageQuotaKey.AntonConquestReward(41, 247, afterResetDay), default));

        await LeaveRunAsync(f, dispatch);

        // Now test 2-player mixed-eligibility party on afterResetDay:
        // Character 1 already claimed afterResetDay reward; Character 3 has NOT.
        // Also fill Character 3's main bag to verify mail overflow fallback!
        var (peer, peerConn) = AddOnlineCharacter(f, accountId: 2, characterId: 3, name: "antonpeer2", level: 85, completedQuests: [2682]);
        await SeedStageClearsAsync(services, f.Session.CharacterId, 41, [243, 244, 245, 246], afterResetDay);
        await SeedStageClearsAsync(services, peer.CharacterId, 41, [243, 244, 245, 246], afterResetDay);
        await SeedRewardClaimAsync(services, f.Session.CharacterId, 41, 247, afterResetDay);
        await GrantItemAsync(f, peer, MagtoniumItemId, 10);
        FormParty(services, f.Session, peer);

        var partyEntry = await EnterViaHandlersAsync(f, dispatch, 247, DungeonDifficulty.Tier2);
        Assert.NotNull(partyEntry);

        // Fill peer's main inventory tabs so the reward overflows to mailbox cleanly.
        await FillMainInventoryTabsAsync(f, peer.CharacterId);

        // Settle boss + play result for both party members, then grant awakening rewards directly to inspect exact grant list.
        await ClearPartyRunAsync(services, [f.Session, peer]);
        var setPlayResult = services.GetRequiredService<SetPlayResultHandler>();
        await setPlayResult.HandleAsync(dispatch, new SetPlayResultRequest(GameMessageMetadata.Empty, 90), default);
        await setPlayResult.HandleAsync(new NetworkDispatchContext(peerConn), new SetPlayResultRequest(GameMessageMetadata.Empty, 90), default);
        var run = services.DungeonRuns().Find(f.Session.CharacterId)!;
        Assert.True(run.IsSettled, "Expected leader run to be settled before granting awakening rewards.");
        Assert.True(services.DungeonRuns().Find(peer.CharacterId)!.IsSettled, "Expected peer run to be settled.");

        var anton = services.GetRequiredService<IAntonConquestDomainService>();
        var granted = await TestGameplay.RunAsync(services, async () =>
        {
            var scope = services.GetRequiredService<DomainTransactionScope>();
            await using var tx = scope.Begin();
            var list = await anton.GrantAwakeningRewardsAsync(run.RunId, [f.Session, peer], default);
            await tx.CommitAsync(default);
            return list;
        });

        // Only peer (eligible) gets an entry; leader (already claimed) is omitted.
        var entry = Assert.Single(granted);
        Assert.Equal(peer.CharacterId, entry.CharacterId);
        Assert.Equal(peer.WireUserId, entry.WireUserId);
        Assert.True(entry.DeliveredToMailbox, "Full inventory should deliver awakening reward via mailbox.");
        Assert.True(f.Scalar($"SELECT COUNT(*) FROM mailbox_attachments WHERE item_template_id = {entry.ItemId}") >= 1);

        // Re-running on same day grants nothing (no double grant).
        var secondAttempt = await TestGameplay.RunAsync(services, async () =>
        {
            var scope = services.GetRequiredService<DomainTransactionScope>();
            await using var tx = scope.Begin();
            var list = await anton.GrantAwakeningRewardsAsync(run.RunId, [f.Session, peer], default);
            await tx.CommitAsync(default);
            return list;
        });
        Assert.Empty(secondAttempt);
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
            SeedCompletedQuest(f, characterId, questId);
    }

    private static void SeedCompletedQuest(ShopFixture f, int characterId, int questId) =>
        f.Sql($"INSERT OR REPLACE INTO character_invisible_flags(character_id,slot_index,flag_value) VALUES({characterId},{questId},1)");

    private static (SelectedSessionIdentity Session, NetworkConnectionContext Connection) AddOnlineCharacter(
        ShopFixture f, int accountId, int characterId, string name, int level, int[] completedQuests)
    {
        f.Sql($"""
            INSERT INTO accounts(account_id,m_id,cera) VALUES({accountId},'{name}',0);
            INSERT INTO characters(character_id,account_id,name,job,level,slot_index,exp)
                VALUES({characterId},{accountId},'{name}',12,{level},0,{f.ExperienceForLevel((byte)level)});
            INSERT INTO character_stats(character_id,carried_gold) VALUES({characterId},100000);
            INSERT INTO character_condition(character_id,pc_room_state) VALUES({characterId},0);
            INSERT INTO character_pvp_record(character_id) VALUES({characterId});
            INSERT INTO character_pvp_skill_state(character_id) VALUES({characterId});
            INSERT INTO character_settings(character_id) VALUES({characterId});
            INSERT INTO character_expert_job(character_id) VALUES({characterId});
            """);
        foreach (var questId in completedQuests)
            SeedCompletedQuest(f, characterId, questId);

        var conn = new NetworkConnectionContext(new($"peer-{characterId}"), NetworkEndpointKind.Game, 10011);
        f.Sender.Outbound.Connections.Add(conn);
        var registry = f.Services.GetRequiredService<OnlineStateRegistry>();
        return TestGameplay.Run(f.Services, () =>
        {
            var online = registry.RegisterConnection(conn).OnlineUserId;
            registry.Authenticate(online, new AccountId(accountId));
            var session = SelectedSessionIdentity.Create(new(accountId), new(characterId), conn.ConnectionId,
                registry.GetRequiredUser(online).Generation, 10011);
            registry.Select(session);
            registry.EnterWorld(session);
            f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>().Begin(
                session, new CharacterPositionState(20, 2, 0, 0, 0), 100);
            f.Services.GetRequiredService<ITownAreaDomainService>().Enter(new TownAreaMember(
                session, new TownAreaKey(1, 0, 0), new CharacterPositionState(0, 0, 0, 0, 0), true));
            var containers = f.Services.GetRequiredService<ICharacterContainerDomainService>();
            var itemStore = f.Services.GetRequiredService<IItemDomainStore>();
            var txAccessor = f.Services.GetRequiredService<Dfo.Server.Abstractions.Transactions.IDomainTransactionAccessor>();
            var placementRules = f.Services.GetRequiredService<IItemPlacementRuleService>();
            var slotRules = f.Services.GetRequiredService<IItemSlotRuleService>();
            containers.Register(session.CharacterId, new PersistentItemContainer(
                ContainerId.ForCharacter(session.CharacterId, InventoryContainerType.Main),
                new(InventoryContainerType.Main, 0), itemStore, txAccessor, placementRules, slotRules));
            containers.Register(session.CharacterId, new PersistentItemContainer(
                ContainerId.ForCharacter(session.CharacterId, InventoryContainerType.Equipment),
                new(InventoryContainerType.Equipment, 0), itemStore, txAccessor, placementRules, slotRules));
            containers.Register(session.CharacterId, new PersistentItemContainer(
                ContainerId.ForAccount(session.AccountId, InventoryContainerType.SharedMaterial),
                new(InventoryContainerType.SharedMaterial, 11), itemStore, txAccessor, placementRules, slotRules));
            return (session, conn);
        });
    }

    private static void FormParty(IServiceProvider services, SelectedSessionIdentity leader, SelectedSessionIdentity member)
    {
        TestGameplay.Run(services, () =>
        {
            var party = services.GetRequiredService<IPartyService>();
            var scope = new PartyDirectoryScope(11, 20, 2);
            var first = new PartyCharacterSnapshot(leader.AccountId, leader.CharacterId, leader.WireUserId, scope);
            var second = new PartyCharacterSnapshot(member.AccountId, member.CharacterId, member.WireUserId, scope);
            Assert.True(party.RequestInvite(first, second, new(0, 0, 0, 0)).Succeeded);
            Assert.True(party.AcceptInvite(second, first).Succeeded);
        });
    }

    private static async Task GrantItemAsync(ShopFixture f, SelectedSessionIdentity session, int itemId, int count)
    {
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            var scope = f.Services.GetRequiredService<DomainTransactionScope>();
            var delivery = f.Services.GetRequiredService<IItemDeliveryDomainService>();
            await using var tx = scope.Begin();
            await delivery.GrantToInventoryAsync(session.AccountId, session.CharacterId,
                [new(itemId, count)], "test", default, mailOverflow: false);
            await tx.CommitAsync(default);
        });
    }

    private static async Task SeedStageClearsAsync(IServiceProvider services, CharacterId character,
        int sequenceKey, int[] dungeonIds, DateOnly day)
    {
        await TestGameplay.RunAsync(services, async () =>
        {
            var scope = services.GetRequiredService<DomainTransactionScope>();
            var events = services.GetRequiredService<IEventService>();
            await using var tx = scope.Begin();
            foreach (var dungeonId in dungeonIds)
                await events.DirectAsync(new AntonConquestStageCleared(character, sequenceKey, dungeonId, day), default);
            await tx.CommitAsync(default);
        });
    }

    private static async Task SeedRewardClaimAsync(IServiceProvider services, CharacterId character,
        int sequenceKey, int dungeonId, DateOnly day)
    {
        await TestGameplay.RunAsync(services, async () =>
        {
            var scope = services.GetRequiredService<DomainTransactionScope>();
            var events = services.GetRequiredService<IEventService>();
            await using var tx = scope.Begin();
            await events.DirectAsync(new AntonConquestRewardClaimed(character, sequenceKey, dungeonId, day), default);
            await tx.CommitAsync(default);
        });
    }

    private static async Task<DungeonRunState?> EnterViaHandlersAsync(ShopFixture f,
        NetworkDispatchContext dispatch, int dungeonId, DungeonDifficulty difficulty)
    {
        await f.Services.GetRequiredService<EnterSelectDungeonHandler>().HandleAsync(
            dispatch, new EnterSelectDungeonRequest(GameMessageMetadata.Empty, 0), default);
        await f.Services.GetRequiredService<SelectDungeonHandler>().HandleAsync(
            dispatch, new SelectDungeonRequest(GameMessageMetadata.Empty, dungeonId, difficulty, 0, 0), default);
        return f.Services.DungeonRuns().Find(f.Session.CharacterId);
    }

    private static ValueTask<DungeonEntryAttempt> EnterAsync(IServiceProvider services,
        SelectedSessionIdentity session, int dungeonId, DungeonDifficulty difficulty) =>
        EnterPartyAsync(services, [session], dungeonId, difficulty);

    private static ValueTask<DungeonEntryAttempt> EnterPartyAsync(IServiceProvider services,
        IReadOnlyList<SelectedSessionIdentity> members, int dungeonId, DungeonDifficulty difficulty)
    {
        var participants = members.Select((member, slot) =>
            new DungeonRunParticipant(member.AccountId, member.CharacterId, (byte)slot, slot == 0)).ToArray();
        var context = new DungeonEntryContext(dungeonId,
            DungeonEntryFacts.None with
            {
                Difficulty = difficulty,
                Intent = DungeonEntryIntent.Interactive,
            },
            RequestMode: 0,
            PracticeMode: 0,
            participants);
        return DungeonEntryRouteDriver.EnterAsync(services, context);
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

    private static async Task ClearPartyRunAsync(IServiceProvider services, SelectedSessionIdentity[] members)
    {
        var runs = services.DungeonRuns();
        var visit = services.GetRequiredService<IDungeonVisitDomainService>();
        var deaths = services.GetRequiredService<IMonsterDeathDomainService>();
        var scope = services.GetRequiredService<DomainTransactionScope>();
        var leader = members[0].CharacterId;
        var started = runs.Find(leader)!;

        await TestGameplay.RunAsync(services, async () =>
        {
            foreach (var cell in Route(started.Layout))
            {
                var current = runs.Find(leader)!;
                if (current.CurrentCell != cell)
                {
                    await using var move = scope.Begin();
                    var moved = await visit.TryMoveAsync(leader, current, cell, default);
                    Assert.NotNull(moved.Visit);
                    await move.CommitAsync(default);
                }
                current = runs.Find(leader)!;
                foreach (var m in members) runs.TryMarkParticipantReady(m.CharacterId, current.RunId, current.RoomVersion);
                foreach (var actor in current.CurrentCellState.Actors.Where(a => a.BlocksClear).OrderBy(a => a.Actor.IsBoss))
                {
                    var req = new MonsterDeathSettlementRequest(members[0], members, current.RunId, current.RoomVersion, actor.Sequence);
                    await using var tx = scope.Begin();
                    await TestEffectFootprints.Run(members, cap => deaths.SettleAsync(req, cap, default));
                    await tx.CommitAsync(default);
                }
            }
            var cleared = runs.Find(leader)!;
            var clear = services.GetRequiredService<IDungeonClearDomainService>();
            Assert.NotNull(await clear.TryOpenClearAsync(members[0].AccountId, leader, cleared.RunId, cleared.RoomVersion, default));
        });
    }

    private static async Task<(bool FoundLimitedMonster, int MonsterCode, int DroppedCount)>
        EnterAndKillFirstLimitedMonsterAsync(
            ShopFixture f, NetworkDispatchContext dispatch, int dungeonId,
            IAntonConquestRuleService antonRules, IDungeonRunDomainService runs, int? targetMonsterCode = null)
    {
        var entered = await EnterViaHandlersAsync(f, dispatch, dungeonId, DungeonDifficulty.Tier2);
        Assert.NotNull(entered);
        var moving = f.Services.GetRequiredService<MoveMapHandler>();
        var loading = f.Services.GetRequiredService<FinishLoadingHandler>();
        var killing = f.Services.GetRequiredService<MonsterDeathHandler>();

        foreach (var cell in Route(entered.Layout))
        {
            if (runs.Find(f.Session.CharacterId)!.CurrentCell != cell)
                await moving.HandleAsync(dispatch, new MoveMapRequest(GameMessageMetadata.Empty, cell.X, cell.Y, 0, 0), default);
            await loading.HandleAsync(dispatch, new FinishLoadingRequest(GameMessageMetadata.Empty, 0, 0), default);
            var room = runs.Find(f.Session.CharacterId)!;
            foreach (var actor in room.CurrentCellState.Actors.Where(a => a.BlocksClear).OrderBy(a => a.Actor.IsBoss))
            {
                var isLimited = antonRules.IsDailyDropLimitedMonster(dungeonId, actor.Actor.Code);
                var matchesTarget = targetMonsterCode is null || actor.Actor.Code == targetMonsterCode.Value;
                var beforeCount = runs.Find(f.Session.CharacterId)!.CurrentCellState.GroundItems.Count;
                await killing.HandleAsync(dispatch, new MonsterDeathRequest(GameMessageMetadata.Empty, actor.Sequence, f.Session.WireUserId), default);
                if (isLimited && matchesTarget)
                {
                    var afterRun = runs.Find(f.Session.CharacterId)!;
                    var personalDrops = afterRun.CurrentCellState.GroundItems
                        .Skip(beforeCount)
                        .Count(item => item.OwnerCharacterId == f.Session.CharacterId);
                    return (true, actor.Actor.Code, personalDrops);
                }
            }
        }
        return (false, 0, 0);
    }

    private static Task LeaveRunAsync(ShopFixture f, NetworkDispatchContext dispatch) =>
        f.Services.GetRequiredService<EplpCommandHandler>().HandleAsync(
            dispatch, new EplpCommandRequest(GameMessageMetadata.Empty, 1, 2), default).AsTask();

    private static async Task FillMainInventoryTabsAsync(ShopFixture f, CharacterId characterId)
    {
        // Occupy every slot across all Main inventory tabs (equip/stackable/material/quest/expert) with valid cores so any reward overflows to mail.
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            var accessor = f.Services.GetRequiredService<Dfo.Server.Abstractions.Transactions.IDomainTransactionAccessor>();
            var scope = (DomainTransactionScope)accessor;
            var store = f.Services.GetRequiredService<IItemDomainStore>();
            await using var tx = scope.Begin();
            var session = store.SessionIn(accessor.Current!);
            var container = ContainerId.ForCharacter(characterId, InventoryContainerType.Main);
            var snapshot = ItemSnapshot.FromCore(StackableItemCore.Create(2, 3037, 1), true);
            // Fill QuickSlot (3..8) through AvatarEmblem (289..351) so equipment/material rewards
            // that also allow quick-slot fallback deterministically overflow to mailbox.
            for (var slot = 3; slot <= 351; slot++)
            {
                if (await session.GetAsync(container, slot, default) is null)
                    await session.PutAsync(container, slot, await session.CreateAsync(snapshot, default), default);
            }
            await tx.CommitAsync(default);
        });
    }

    private static ValueTask QuerySequentialAsync(ShopFixture f, int key)
    {
        var body = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)key);
        return SendRawAsync(f, 0x035D, body);
    }

    private static ValueTask SendRawAsync(ShopFixture f, ushort type, byte[] body) =>
        EffectRequestTransport.SendRaw(f, new(1, type, 0, EffectRequestTransport.FreshSequence(f)), body);

    private static int FindFrameIndex(ShopFixture f, ushort notiType, int startIndex = 0)
    {
        for (var i = startIndex; i < f.Sender.Outbound.Frames.Count; i++)
        {
            var frame = f.Sender.Outbound.Frames[i];
            if (frame.Length >= 15 && frame[0] == 0
                && BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)) == notiType)
                return i;
        }
        return -1;
    }

    private static byte[] LastFrameBody(ShopFixture f, ushort notiType) =>
        f.Sender.Outbound.Frames.Last(frame =>
            frame.Length >= 15 && frame[0] == 0
            && BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1)) == notiType)[15..];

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
