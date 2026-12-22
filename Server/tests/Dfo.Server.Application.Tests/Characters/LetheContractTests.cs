using System.Buffers.Binary;
using System.Collections.Immutable;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Initialization;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Initialization;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.OneDayLethe;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Characters;

public sealed class LetheContractTests
{
    [Fact]
    public void OneDayLethe_and_OneDayLetheInit_codecs_match_A21_static_wire_layout()
    {
        var decoder = new OneDayLetheDecoder();
        var decoded = Assert.IsType<OneDayLetheRequest>(decoder.Decode(GameMessageMetadata.Empty, new byte[] { 0x01 }));
        Assert.Equal((byte)1, decoded.Action);
        Assert.Throws<InvalidDataException>(() => decoder.Decode(GameMessageMetadata.Empty, ReadOnlySpan<byte>.Empty));
        Assert.Throws<InvalidDataException>(() => decoder.Decode(GameMessageMetadata.Empty, new byte[] { 0x01, 0x00 }));

        var responseEncoder = new OneDayLetheResponseEncoder();
        AssertFrame(responseEncoder.Encode(new OneDayLetheResponse(true)).Single(), 0x01, 0x00D2, [0x01]);
        AssertFrame(responseEncoder.Encode(new OneDayLetheResponse(false, 1)).Single(), 0x01, 0x00D2, [0x00, 0x01]);
        AssertFrame(responseEncoder.Encode(new OneDayLetheResponse(false, 3)).Single(), 0x01, 0x00D2, [0x00, 0x03]);

        var noticeEncoder = new OneDayLetheInitEncoder();
        AssertFrame(noticeEncoder.Encode(new OneDayLetheInitNotification(OneDayLetheInitKind.Expired, 0)).Single(), 0x00, 0x00B4, [0x01, 0x00]);
        AssertFrame(noticeEncoder.Encode(new OneDayLetheInitNotification(OneDayLetheInitKind.SnapshotSaved, 1)).Single(), 0x00, 0x00B4, [0x02, 0x01]);
        AssertFrame(noticeEncoder.Encode(new OneDayLetheInitNotification(OneDayLetheInitKind.SnapshotSaved, 2)).Single(), 0x00, 0x00B4, [0x02, 0x02]);
        Assert.Equal(new OneDayLetheInitNotification(OneDayLetheInitKind.Expired, 0),
            OneDayLetheInitNotification.FromDomain(new LetheContractNotice(LetheContractNoticeKind.Expired)));
        Assert.Equal(new OneDayLetheInitNotification(OneDayLetheInitKind.SnapshotSaved, 2),
            OneDayLetheInitNotification.FromDomain(new LetheContractNotice(LetheContractNoticeKind.SnapshotCaptured, 1)));
    }

    [Fact]
    public async Task Dual_pages_and_tp_skills_reset_repeatedly_without_overwriting_snapshot_and_restore_on_online_expiry()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        var sender = new LearningSender();
        await using var f = CreateFixture(sender, clock);
        await f.SeedAsync();

        // Unlock page 1 and seed distinct normal SP + TP skills with custom commands on both pages.
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.State.UnlockAsync(new(71), new(1), default);
            await tx.CommitAsync(default);
        });
        f.Sql("""
            INSERT INTO character_skills(character_id,mode,page_index,slot,skill_id,level,extra_values)
            VALUES(71,'pve',0,8,6,2,X'0102'),(71,'pve',1,16,2,3,X'0A0B'),(71,'pve',1,17,6,1,NULL);
            """);

        var originalPage0 = await ReadSkillsAsync(f, 71, 0);
        var originalPage1 = await ReadSkillsAsync(f, 71, 1);
        var originalSp0 = (await f.Services.GetRequiredService<ICharacterSkillPointDomainService>().LedgerAsync(new(71), default))!.For(new(0)).Sp;
        var originalTp0 = (await f.Services.GetRequiredService<ICharacterSkillPointDomainService>().LedgerAsync(new(71), default))!.For(new(0)).Tp;
        var originalSp1 = (await f.Services.GetRequiredService<ICharacterSkillPointDomainService>().LedgerAsync(new(71), default))!.For(new(1)).Sp;
        var originalTp1 = (await f.Services.GetRequiredService<ICharacterSkillPointDomainService>().LedgerAsync(new(71), default))!.For(new(1)).Tp;

        // Grant Lethe contract for 1 day (33) and capture initial snapshot.
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<IPremiumServiceDomainService>().For(new(1))
                .AddDaysAsync(PremiumServiceType.LetheContract, 1, default);
            var captured = await f.Services.GetRequiredService<ILetheContractDomainService>()
                .EnsureCapturedOnActivationAsync(new(1), new(71), default);
            Assert.Equal(new byte[] { 0, 1 }, captured);
            await tx.CommitAsync(default);
        });

        // Reset active page 0 via CMD 0x00D2: resets both SP and TP skills on page 0 only, leaves page 1 intact.
        sender.Messages.Clear();
        await DispatchOneDayLetheAsync(f);
        Assert.Contains(sender.Messages, m => m is SkillStateMessage);
        var ack0 = Assert.Single(sender.Messages.OfType<OneDayLetheResponse>());
        Assert.True(ack0.Success);
        Assert.DoesNotContain(sender.Messages, m => m is OneDayLetheInitNotification);

        var afterReset0 = await ReadSkillsAsync(f, 71, 0);
        Assert.All(afterReset0, row => Assert.Equal(4, row.SkillId)); // only free baseline skill 4 remains
        Assert.Equal(originalPage1, await ReadSkillsAsync(f, 71, 1)); // page 1 untouched

        // Learn experimental skills on page 0, then repeat CMD 0x00D2 twice (including duplicate rapid request).
        var learnExp = await f.LearnAsync([new(2, 0, 2), new(6, 0, 1)], page: 0);
        Assert.Equal(CharacterSkillLearningRejection.None, learnExp.Rejection);
        await DispatchOneDayLetheAsync(f);
        await DispatchOneDayLetheAsync(f);
        Assert.All(await ReadSkillsAsync(f, 71, 0), row => Assert.Equal(4, row.SkillId));

        // Switch to page 1 and reset page 1 via CMD 0x00D2.
        Assert.Equal(1, await f.ToggleAsync(0));
        await DispatchOneDayLetheAsync(f);
        Assert.All(await ReadSkillsAsync(f, 71, 1), row => Assert.Equal(4, row.SkillId));

        // Renew Lethe and align the other two expiries with it, then simulate relog while Lethe is still active.
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            var premiums = f.Services.GetRequiredService<IPremiumServiceDomainService>().For(new(1));
            var lethe = await premiums.AddDaysAsync(PremiumServiceType.LetheContract, 3, default);
            Assert.Equal(lethe.ExpiresAtUnixSeconds,
                (await premiums.AddDaysAsync(PremiumServiceType.CrystalContract, 4, default)).ExpiresAtUnixSeconds);
            Assert.Equal(lethe.ExpiresAtUnixSeconds,
                (await premiums.AddDaysAsync(PremiumServiceType.GrowthContract, 4, default)).ExpiresAtUnixSeconds);
            var capturedOnRenew = await f.Services.GetRequiredService<ILetheContractDomainService>()
                .EnsureCapturedOnActivationAsync(new(1), new(71), default);
            Assert.Empty(capturedOnRenew);
            await f.Services.GetRequiredService<ILetheContractDomainService>()
                .ReconcileOnEntryAsync(new(1), StubActiveCharacter(71), default);
            await tx.CommitAsync(default);
        });
        Assert.False(await f.Services.GetRequiredService<ILetheContractDomainService>().HasPendingNoticeAsync(new(71), default));

        clock.Advance(TimeSpan.FromDays(4) - TimeSpan.FromSeconds(1));
        sender.Messages.Clear();
        Assert.True(await RefreshPremiumAsync(f));
        Assert.IsType<PremiumServiceStateMessage>(Assert.Single(sender.Messages));

        clock.Advance(TimeSpan.FromSeconds(1));
        sender.Messages.Clear();
        Assert.True(await RefreshPremiumAsync(f));

        Assert.Collection(sender.Frames,
            frame => AssertContractCleared(frame, 97),
            frame => AssertContractCleared(frame, 84),
            frame => AssertContractCleared(frame, 33),
            frame => AssertFrameHeader(frame, 0x00, 0x0013),
            frame => AssertFrame(frame, 0x00, 0x00B4, [0x01, 0x00]),
            frame => AssertFrameHeader(frame, 0x01, 0x036F));

        // Verify exact restoration of both pages (slots, skill IDs, levels, extra_values) and derived SP/TP.
        Assert.Equal(originalPage0, await ReadSkillsAsync(f, 71, 0));
        Assert.Equal(originalPage1, await ReadSkillsAsync(f, 71, 1));
        var restoredLedger = (await f.Services.GetRequiredService<ICharacterSkillPointDomainService>().LedgerAsync(new(71), default))!;
        Assert.Equal(originalSp0, restoredLedger.For(new(0)).Sp);
        Assert.Equal(originalTp0, restoredLedger.For(new(0)).Tp);
        Assert.Equal(originalSp1, restoredLedger.For(new(1)).Sp);
        Assert.Equal(originalTp1, restoredLedger.For(new(1)).Tp);
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_lethe_snapshot_pages WHERE character_id=71"));
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_lethe_snapshot_skills WHERE character_id=71"));

        sender.Messages.Clear();
        Assert.False(await RefreshPremiumAsync(f));
        Assert.Empty(sender.Frames);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unchanged_premium_state_still_retries_lethe_restore_after_transaction_failure(bool interruptDelivery)
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        var sender = new LearningSender();
        await using var f = CreateFixture(sender, clock);
        await f.SeedAsync();

        // Lethe starts and expires between two refreshes in the same premium period.
        var refresh = f.Services.GetRequiredService<ISelectedSessionRefreshDomainService>();
        var period = refresh.CurrentPeriod(SelectedSessionRefreshTopic.Premium);
        Assert.True(await RefreshPremiumAsync(f));
        Assert.IsType<PremiumServiceStateMessage>(Assert.Single(sender.Messages));

        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.State.ReconcileLevelAsync(new(71), default);
            await f.Services.GetRequiredService<IPremiumServiceDomainService>().For(new(1))
                .ExtendAsync(PremiumServiceType.LetheContract, TimeSpan.FromMinutes(1), default);
            await tx.CommitAsync(default);
        });
        var originalSkills = await ReadSkillsAsync(f, 71, 0);
        Assert.Contains(originalSkills, skill => skill.SkillId == 1);
        await DispatchOneDayLetheAsync(f);
        Assert.True(Assert.Single(sender.Messages.OfType<OneDayLetheResponse>()).Success);
        var resetSkills = await ReadSkillsAsync(f, 71, 0);
        Assert.DoesNotContain(resetSkills, skill => skill.SkillId == 1);

        f.Sql("""
            CREATE TRIGGER reject_lethe_snapshot_deletion BEFORE DELETE ON character_lethe_snapshot_pages
            WHEN OLD.character_id=71 BEGIN SELECT RAISE(ABORT,'injected Lethe restore failure'); END;
            """);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(period, refresh.CurrentPeriod(SelectedSessionRefreshTopic.Premium));
        sender.Messages.Clear();

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => RefreshPremiumAsync(f).AsTask());
        Assert.Contains("injected Lethe restore failure", failure.ToString());
        Assert.Equal(resetSkills, await ReadSkillsAsync(f, 71, 0));
        Assert.Equal(1, f.Scalar("SELECT COUNT(*) FROM character_lethe_snapshot_pages WHERE character_id=71"));
        Assert.Empty(sender.Frames);

        f.Sql("DROP TRIGGER reject_lethe_snapshot_deletion");
        if (interruptDelivery)
        {
            var lethe = f.Services.GetRequiredService<ILetheContractDomainService>();
            await TestGameplay.RunAsync(f.Services, async () =>
            {
                await using var tx = f.Scope.Begin();
                Assert.True((await lethe.RestoreExpiredOnlineAsync(f.Session, default)).Restored);
                await tx.CommitAsync(default);
            });
            // A completed restore crossed a period boundary before the timer could register its batch.
            Assert.True(await lethe.HasPendingNoticeAsync(new(71), default));
            Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_lethe_snapshot_pages WHERE character_id=71"));
            clock.Advance(TimeSpan.FromDays(1));
            Assert.False(refresh.IsCurrent(SelectedSessionRefreshTopic.Premium, period, f.Session));
        }
        Assert.True(await RefreshPremiumAsync(f));
        Assert.Equal(originalSkills, await ReadSkillsAsync(f, 71, 0));
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_lethe_snapshot_pages WHERE character_id=71"));
        Assert.Collection(sender.Frames,
            frame => AssertContractCleared(frame, 33),
            frame => AssertFrameHeader(frame, 0x00, 0x0013),
            frame => AssertFrame(frame, 0x00, 0x00B4, [0x01, 0x00]),
            frame => AssertFrameHeader(frame, 0x01, 0x036F));

        sender.Messages.Clear();
        Assert.False(await RefreshPremiumAsync(f));
        Assert.Empty(sender.Frames);
    }

    [Fact]
    public async Task Offline_expiry_restores_on_next_entry_and_queues_single_expiry_notice()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        var sender = new LearningSender();
        await using var f = CreateFixture(sender, clock);
        await f.SeedAsync();
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.State.ReconcileLevelAsync(new(71), default);
            await tx.CommitAsync(default);
        });
        f.Sql("INSERT INTO character_skills(character_id,mode,page_index,slot,skill_id,level,extra_values) VALUES(71,'pve',0,8,6,2,X'0304');");
        var originalPage0 = await ReadSkillsAsync(f, 71, 0);

        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<IPremiumServiceDomainService>().For(new(1))
                .AddDaysAsync(PremiumServiceType.LetheContract, 1, default);
            await tx.CommitAsync(default);
        });

        // First CMD 0x00D2 captures snapshot lazily (since granted directly) and emits NOTI 0x00B4 (2, 1).
        await DispatchOneDayLetheAsync(f);
        var savedNotice = Assert.Single(sender.Messages.OfType<OneDayLetheInitNotification>());
        Assert.Equal(OneDayLetheInitKind.SnapshotSaved, savedNotice.Kind);
        Assert.Equal((byte)1, savedNotice.Param);
        Assert.All(await ReadSkillsAsync(f, 71, 0), row => Assert.Equal(4, row.SkillId));

        // Character logs out and contract expires offline.
        clock.Advance(TimeSpan.FromDays(2));

        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<ILetheContractDomainService>()
                .ReconcileOnEntryAsync(new(1), StubActiveCharacter(71), default);
            await tx.CommitAsync(default);
        });

        Assert.Equal(originalPage0, await ReadSkillsAsync(f, 71, 0));
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_lethe_snapshot_pages WHERE character_id=71"));

        var lethe = f.Services.GetRequiredService<ILetheContractDomainService>();
        Assert.True(await lethe.HasPendingNoticeAsync(new(71), default));
        LetheContractNotice? consumed = null;
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            consumed = await lethe.ConsumePendingNoticeAsync(new(71), default);
            await tx.CommitAsync(default);
        });
        Assert.Equal(new LetheContractNotice(LetheContractNoticeKind.Expired), consumed);
        Assert.False(await lethe.HasPendingNoticeAsync(new(71), default));
    }

    [Fact]
    public async Task Stale_reset_request_after_expiry_restores_immediately_and_returns_not_contract_user()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        var sender = new LearningSender();
        await using var f = CreateFixture(sender, clock);
        await f.SeedAsync();
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.State.ReconcileLevelAsync(new(71), default);
            await tx.CommitAsync(default);
        });
        var originalPage0 = await ReadSkillsAsync(f, 71, 0);

        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<IPremiumServiceDomainService>().For(new(1))
                .AddDaysAsync(PremiumServiceType.LetheContract, 1, default);
            await tx.CommitAsync(default);
        });

        await DispatchOneDayLetheAsync(f);
        Assert.All(await ReadSkillsAsync(f, 71, 0), row => Assert.Equal(4, row.SkillId));

        // Contract expires before the 1-minute refresh tick runs; player clicks reset.
        clock.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(5));
        sender.Messages.Clear();
        await DispatchOneDayLetheAsync(f);

        var response = Assert.Single(sender.Messages.OfType<OneDayLetheResponse>());
        Assert.False(response.Success);
        Assert.Equal((byte)3, response.ErrorCode);
        Assert.Contains(sender.Messages, m => m is PremiumGrantedMessage { Premium.PremiumType: 33, Premium.ExpiresAtUnixSeconds: 0 });
        Assert.Contains(sender.Messages, m => m is SkillStateMessage);
        Assert.Contains(sender.Messages, m => m is OneDayLetheInitNotification { Kind: OneDayLetheInitKind.Expired, Param: 0 });
        Assert.Equal(originalPage0, await ReadSkillsAsync(f, 71, 0));
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_lethe_snapshot_pages WHERE character_id=71"));
    }

    [Fact]
    public async Task Refuses_without_contract_in_duel_channel_and_outside_town_and_isolates_other_characters_and_river_lethe()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        var sender = new LearningSender();
        await using var f = CreateFixture(sender, clock);
        await f.SeedAsync();

        // Add sibling character 73 on the SAME account 1 with its own skill build.
        var exp85 = f.Services.GetRequiredService<Dfo.Server.Abstractions.World.IExperienceRuleService>()
            .CharacterScale().ExperienceForLevel(85);
        f.Sql($"""
            INSERT INTO characters(character_id,account_id,name,job,grow_type,level,exp,bonus_sp,bonus_tp,slot_index)
            VALUES(73,1,'sibling',12,0,85,{exp85},0,0,1);
            INSERT INTO character_skills(character_id,mode,page_index,slot,skill_id,level,extra_values)
            VALUES(73,'pve',0,7,1,3,X'05');
            """);
        var siblingBefore = await ReadSkillsAsync(f, 73, 0);

        // 1. Without Lethe contract: CMD 0x00D2 fails with errorCode 3, leaves skills and ordinary River of Lethe refund untouched.
        await DispatchOneDayLetheAsync(f);
        var noContract = Assert.Single(sender.Messages.OfType<OneDayLetheResponse>());
        Assert.False(noContract.Success);
        Assert.Equal((byte)3, noContract.ErrorCode);
        Assert.Equal(0, f.Scalar("SELECT COUNT(*) FROM character_lethe_snapshot_pages"));

        // Ordinary LearnSkill refund without item 3 still requires River of Lethe (item 3).
        var ordinaryRefund = await f.LearnAsync([new(1, 1, 1)]);
        Assert.Equal(CharacterSkillLearningRejection.ResetItemRequired, ordinaryRefund.Rejection);

        // 2. Grant Lethe contract; leaving town (entering dungeon) rejects CMD 0x00D2 with errorCode 1.
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<IPremiumServiceDomainService>().For(new(1))
                .AddDaysAsync(PremiumServiceType.LetheContract, 1, default);
            await tx.CommitAsync(default);
        });
        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>()
            .LeaveTown(f.Session, TownAreaDepartureReason.DungeonEntry));
        sender.Messages.Clear();
        await DispatchOneDayLetheAsync(f);
        var outOfTown = Assert.Single(sender.Messages.OfType<OneDayLetheResponse>());
        Assert.False(outOfTown.Success);
        Assert.Equal((byte)1, outOfTown.ErrorCode);

        // Return to town, reset character 71, then expire contract: sibling character 73 on same account must remain untouched!
        TestGameplay.Run(f.Services, () => f.Services.GetRequiredService<ITownAreaDomainService>().Enter(new TownAreaMember(
            f.Session, new TownAreaKey(1, 0, 0), new CharacterPositionState(0, 0, 0, 0, 0), true)));
        await DispatchOneDayLetheAsync(f);
        Assert.Equal(siblingBefore, await ReadSkillsAsync(f, 73, 0));

        clock.Advance(TimeSpan.FromDays(2));
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<ILetheContractDomainService>()
                .ReconcileOnEntryAsync(new(1), StubActiveCharacter(71), default);
            await f.Services.GetRequiredService<ILetheContractDomainService>()
                .ReconcileOnEntryAsync(new(1), StubActiveCharacter(73), default);
            await tx.CommitAsync(default);
        });
        Assert.Equal(siblingBefore, await ReadSkillsAsync(f, 73, 0));
        Assert.False(await f.Services.GetRequiredService<ILetheContractDomainService>().HasPendingNoticeAsync(new(73), default));

        // 3. Duel channel rejects CMD 0x00D2 with errorCode 1.
        var duelSender = new LearningSender();
        await using var duel = CreateFixture(duelSender, clock, skillGroup: SkillGroup.Duel);
        await duel.SeedAsync();
        await TestGameplay.RunAsync(duel.Services, async () =>
        {
            await using var tx = duel.Scope.Begin();
            await duel.Services.GetRequiredService<IPremiumServiceDomainService>().For(new(1))
                .AddDaysAsync(PremiumServiceType.LetheContract, 1, default);
            await tx.CommitAsync(default);
        });
        await DispatchOneDayLetheAsync(duel);
        var duelRefusal = Assert.Single(duelSender.Messages.OfType<OneDayLetheResponse>());
        Assert.False(duelRefusal.Success);
        Assert.Equal((byte)1, duelRefusal.ErrorCode);
    }

    [Fact]
    public async Task LearnSkill_refund_is_free_under_active_lethe_contract_without_consuming_river_lethe_and_restores_on_expiry()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 12, 12, 0, 0, TimeSpan.Zero));
        var sender = new LearningSender();
        await using var f = CreateFixture(sender, clock);
        await f.SeedAsync();
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.State.ReconcileLevelAsync(new(71), default);
            await tx.CommitAsync(default);
        });
        var originalPage0 = await ReadSkillsAsync(f, 71, 0);

        // Grant Lethe contract (type 33) with ZERO River of Lethe (item 3) in inventory.
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<IPremiumServiceDomainService>().For(new(1))
                .AddDaysAsync(PremiumServiceType.LetheContract, 1, default);
            await tx.CommitAsync(default);
        });

        // Live A21 skill window reset/refund sends CMD 0x001D with refund=1: must succeed for free and capture snapshot.
        var refund1 = await f.LearnAsync([new(1, 1, 2)]);
        Assert.Equal(CharacterSkillLearningRejection.None, refund1.Rejection);
        Assert.NotNull(refund1.Receipt);
        Assert.Null(refund1.Receipt!.Inventory);
        Assert.Equal(new byte[] { 0 }, refund1.Receipt.CapturedLethePages);
        Assert.All(await ReadSkillsAsync(f, 71, 0), row => Assert.Equal(4, row.SkillId));

        // Repeat learn + refund via CMD 0x001D: still free, does NOT overwrite original snapshot.
        Assert.Equal(CharacterSkillLearningRejection.None, (await f.LearnAsync([new(2, 0, 3)])).Rejection);
        var refund2 = await f.LearnAsync([new(2, 1, 3)]);
        Assert.Equal(CharacterSkillLearningRejection.None, refund2.Rejection);
        Assert.Empty(refund2.Receipt!.CapturedLethePages);

        // After expiry, skills restore to original pre-contract state and CMD 0x001D refund requires River of Lethe again.
        clock.Advance(TimeSpan.FromDays(2));
        await TestGameplay.RunAsync(f.Services, async () =>
        {
            await using var tx = f.Scope.Begin();
            await f.Services.GetRequiredService<ILetheContractDomainService>()
                .ReconcileOnEntryAsync(new(1), StubActiveCharacter(71), default);
            await tx.CommitAsync(default);
        });
        Assert.Equal(originalPage0, await ReadSkillsAsync(f, 71, 0));

        var afterExpiry = await f.LearnAsync([new(1, 1, 1)]);
        Assert.Equal(CharacterSkillLearningRejection.ResetItemRequired, afterExpiry.Rejection);
    }

    [PvfFact]
    public async Task Real_pvf_lethe_box_490700025_grants_and_renews_type_33_while_cerashop_117465_remains_refused()
    {
        using var shop = new CeraShopFixture(useArchive: true);
        // Seed a character skill row so we verify snapshot capture and non-overwrite on renewal.
        await TestGameplay.RunAsync(shop.Host.Services, async () =>
        {
            await using var tx = shop.Host.Services.GetRequiredService<Dfo.Server.Application.Transactions.DomainTransactionScope>().Begin();
            await shop.Host.Services.GetRequiredService<ICharacterSkillTable>()
                .InsertAsync(shop.Host.Session.CharacterId, 0, 7, 1, 5, default);
            await tx.CommitAsync(default);
        });

        // 1. Verify PVF premiumlist_new.etc resolves type 33 duration items.
        var definitions = shop.Host.Services.GetRequiredService<IPackageOpeningDefinitionSource>();
        var day1 = await definitions.GetRewardAsync(2749321, default);
        var day3 = await definitions.GetRewardAsync(720, default);
        var day7 = await definitions.GetRewardAsync(920, default);
        Assert.NotNull(day1);
        Assert.Equal((int)PremiumServiceType.LetheContract, day1!.PremiumType);
        Assert.Equal(TimeSpan.FromDays(1), day1.PremiumDuration);
        Assert.Equal(((int)PremiumServiceType.LetheContract, TimeSpan.FromDays(3)), (day3!.PremiumType, day3.PremiumDuration));
        Assert.Equal(((int)PremiumServiceType.LetheContract, TimeSpan.FromDays(7)), (day7!.PremiumType, day7.PremiumDuration));

        // 2. CeraShop 117465 (fake 1-CERA Lethe contract) MUST remain refused.
        var shopRules = shop.Host.Services.GetRequiredService<ICeraShopRuleService>();
        Assert.False(shopRules.SellsPremium((int)PremiumServiceType.LetheContract));
        var quote = await shopRules.QuoteAsync(
            new CeraShopPurchaseInput(0, 0, 0, [CeraShopTestContent.Entry(117465)]),
            85,
            shop.Host.Clock.GetUtcNow(),
            1,
            default);
        Assert.Null(quote.Quote);

        // 3. Open two real PVF 490700025 boxes: first activates (+1d) & captures snapshot; second renews (+2d) without overwriting snapshot.
        await shop.Host.Seed(80, 490700025, 2);
        var first = await OpeningDomainTestDriver.Package(shop.Host, shop.Host.Session, new(80, ImmutableArray<int>.Empty));
        Assert.NotNull(first.Receipt);
        var granted1 = Assert.Single(first.Receipt!.ChangedPremiums);
        Assert.Equal((int)PremiumServiceType.LetheContract, granted1.PremiumType);
        Assert.Equal(shop.Host.Clock.GetUtcNow().AddDays(1).ToUnixTimeSeconds(), granted1.ExpiresAtUnixSeconds);
        Assert.Equal(new byte[] { 0 }, first.Receipt.CapturedLethePages);

        // Mutate skill level after first box to prove renewal does not overwrite snapshot.
        await TestGameplay.RunAsync(shop.Host.Services, async () =>
        {
            await using var tx = shop.Host.Services.GetRequiredService<Dfo.Server.Application.Transactions.DomainTransactionScope>().Begin();
            await shop.Host.Services.GetRequiredService<ICharacterSkillTable>()
                .SetLevelAsync(shop.Host.Session.CharacterId, 0, 7, 1, default);
            await tx.CommitAsync(default);
        });

        var second = await OpeningDomainTestDriver.Package(shop.Host, shop.Host.Session, new(80, ImmutableArray<int>.Empty));
        Assert.NotNull(second.Receipt);
        var granted2 = Assert.Single(second.Receipt!.ChangedPremiums);
        Assert.Equal(shop.Host.Clock.GetUtcNow().AddDays(2).ToUnixTimeSeconds(), granted2.ExpiresAtUnixSeconds);
        Assert.Empty(second.Receipt.CapturedLethePages);

        var savedPages = await shop.Host.Services.GetRequiredService<ICharacterLetheSnapshotTable>()
            .ReadPagesAsync(shop.Host.Session.CharacterId, default);
        var savedSkill = Assert.Single(Assert.Single(savedPages).Skills);
        Assert.Equal(5, savedSkill.Level);

        // 4. GM Initialization rule allows contract type 33 (遗忘之契约).
        var initRules = shop.Host.Services.GetRequiredService<IInitializationRuleService>();
        var options = await initRules.OptionsAsync(default);
        Assert.Contains(options.Contracts, c => c.Value == (int)PremiumServiceType.LetheContract);
        await initRules.ValidateAsync(new AccountInitialization(0, 0, 0, 0, [new((int)PremiumServiceType.LetheContract, 3)]), default);
    }

    private static LearningFixture CreateFixture(LearningSender sender, FixedClock clock, SkillGroup skillGroup = SkillGroup.Pve) =>
        new(configure: services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            new ProtocolModule().ConfigureServices(services, new ConfigurationBuilder().Build());
            sender.Use(RecordedOutbound.AddTo(services));
        }, skillGroup: skillGroup);

    private static async ValueTask DispatchOneDayLetheAsync(LearningFixture fixture, byte action = 1, ushort sequence = 1)
    {
        var connection = TestGameplay.Run(fixture.Services, () =>
        {
            fixture.Services.GetRequiredService<IOnlineUserQueryDomainService>()
                .TryGetByConnection(fixture.Session.ConnectionId, out var user);
            return user!.Connection;
        });
        var body = new byte[] { action };
        var metadata = new GameMessageMetadata(1, 0x00D2, 0, sequence) { InboundOrdinal = sequence, SequenceIsFresh = true }
            .WithRawBody(body);
        var decoder = fixture.Services.GetServices<GameMessageDecoderRegistration>()
            .Single(x => x.Selector == 1 && x.Type == 0x00D2);
        var request = ((IGameMessageDecoder)fixture.Services.GetRequiredService(decoder.DecoderType))
            .Decode(metadata, body)!;
        await fixture.Services.GetRequiredService<INetworkMessageDispatcher>()
            .DispatchAsync(new(connection), request, default);
    }

    private static async ValueTask<(int Slot, int SkillId, int Level, string Extra)[]> ReadSkillsAsync(
        LearningFixture fixture, int characterId, int pageIndex)
    {
        var rows = await fixture.Services.GetRequiredService<ICharacterSkillTable>()
            .ReadEntryAsync(new(characterId), default, SkillGroup.Pve);
        return rows.Where(r => r.PageIndex == pageIndex)
            .OrderBy(r => r.Slot)
            .Select(r => (r.Slot, r.SkillId, r.Level, Convert.ToHexString(r.ExtraValues)))
            .ToArray();
    }

    private static void AssertFrame(byte[] frame, byte expectedClass, ushort expectedType, byte[] expectedBody)
    {
        AssertFrameHeader(frame, expectedClass, expectedType);
        Assert.Equal(expectedBody, frame[15..]);
    }

    private static void AssertFrameHeader(byte[] frame, byte expectedClass, ushort expectedType)
    {
        Assert.Equal(expectedClass, frame[0]);
        Assert.Equal(expectedType, BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(1, 2)));
    }

    private static void AssertContractCleared(byte[] frame, byte type) =>
        AssertFrame(frame, 0x00, 0x0042, [2, 0, type, 0, 0, 0, 0, 0, 0, 0, 0]);

    private static ValueTask<bool> RefreshPremiumAsync(LearningFixture fixture)
    {
        var period = fixture.Services.GetRequiredService<ISelectedSessionRefreshDomainService>()
            .CurrentPeriod(SelectedSessionRefreshTopic.Premium);
        return fixture.Services.GetRequiredService<ICommandBus>().SendInternalAsync(
            new RefreshPremiumSessionCommand(period, fixture.Session), TimerOrigin(), default);
    }

    private static InternalCommandOrigin TimerOrigin() =>
        new(GameplayCallSource.Timer, GameplayCallChain.NewRoot(GameplayCallSource.Timer), nameof(RefreshPremiumSessionCommand));

    private static ActiveCharacterState StubActiveCharacter(int characterId) =>
        new(
            new CharacterIdentityState(new(characterId), 0, "lethe"u8.ToArray(), 12, 0),
            new CharacterProgressionState(85, 0),
            new CharacterFatigueState(156, 0),
            new CharacterPositionState(1, 0, 0, 0, 0),
            DateTimeOffset.UnixEpoch);

    private sealed class FixedClock(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset current = start;
        public override DateTimeOffset GetUtcNow() => current;
        public void Advance(TimeSpan delta) => current = current.Add(delta);
    }

    private sealed class LearningSender
    {
        private RecordedOutbound? outbound;
        private RecordedOutbound Outbound =>
            outbound ?? throw new InvalidOperationException("The fixture has not been built.");
        public RecordedMessages<IServerNetworkMessage> Messages => Outbound.Messages;
        public IReadOnlyList<byte[]> Frames => Outbound.Frames;
        public void Use(RecordedOutbound recorded) => outbound = recorded;
    }
}
