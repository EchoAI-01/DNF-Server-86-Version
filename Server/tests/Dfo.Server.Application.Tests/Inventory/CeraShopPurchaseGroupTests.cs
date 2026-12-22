using System.Buffers.Binary;
using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.CeraShopPurchase;
using Dfo.Server.Protocol.Game.SelectCharacter.Entry;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Inventory;

public sealed class CeraShopPurchaseGroupTests
{
    private const int EventId = 132;
    private const int GratitudeProduct = 103944; // 490700699, 888 CERA, group 70153
    private const int CelebrationProduct = 103945; // 490700700, 1888 CERA, group 70152
    private const int FortuneProduct = 103946; // 490700701, 2888 CERA, group 70151
    private const int LuckyBagItemId = 490700702;

    private static async Task<long> ConfigureEventAsync(CeraShopFixture shop, long expectedRevision,
        DateTimeOffset startsAt, DateTimeOffset endsAt)
    {
        var management = shop.Host.Services.GetRequiredService<IEventManagementDomainService>();
        var list = await TestGameplay.RunAsync(shop.Host.Services, async () =>
        {
            await using var transaction = shop.Host.Services.GetRequiredService<DomainTransactionScope>().Begin();
            var result = await management.ChangeAsync(new EventChange(EventId, expectedRevision, "configure",
                "2017新年礼盒", "新年礼盒", "活动说明", "", "", startsAt, endsAt), "gm", shop.Host.Clock.GetUtcNow(), default);
            await transaction.CommitAsync(default);
            return result;
        });
        return list.Entries.Single(e => e.EventId == EventId).Revision;
    }

    private static async Task<long> ToggleEventAsync(CeraShopFixture shop, long expectedRevision, string action)
    {
        var management = shop.Host.Services.GetRequiredService<IEventManagementDomainService>();
        var list = await TestGameplay.RunAsync(shop.Host.Services, async () =>
        {
            await using var transaction = shop.Host.Services.GetRequiredService<DomainTransactionScope>().Begin();
            var result = await management.ChangeAsync(new EventChange(EventId, expectedRevision, action),
                "gm", shop.Host.Clock.GetUtcNow(), default);
            await transaction.CommitAsync(default);
            return result;
        });
        return list.Entries.Single(e => e.EventId == EventId).Revision;
    }

    private static async Task<long> OpenEventNowAsync(CeraShopFixture shop, TimeSpan? duration = null)
    {
        var now = shop.Host.Clock.GetUtcNow();
        var rev = await ConfigureEventAsync(shop, 0, now.AddMinutes(-5), now.Add(duration ?? TimeSpan.FromDays(7)));
        return await ToggleEventAsync(shop, rev, "enable");
    }

    [SkippableFact]
    public async Task Event_132_projection_and_live_open_boundaries_gate_new_year_gift_boxes()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        var projection = shop.Host.Services.GetRequiredService<IEventPlayerProjectionDomainService>();
        var account = shop.Host.Session.AccountId;
        var now = shop.Host.Clock.GetUtcNow();

        // Disabled by default: 0x006C omits 132 and all 3 boxes are refused with no side effects.
        Assert.DoesNotContain((await projection.ReadAtAsync(account, now, default)).Information, info => info.EventId == EventId);
        Assert.False(await projection.IsClientEventOpenAsync(account, EventId, now, default));
        foreach (var product in new[] { GratitudeProduct, CelebrationProduct, FortuneProduct })
            Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(CeraShopTestContent.Entry(product))).Rejection);
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));

        // Scheduled in the future: before StartsAt is still closed.
        var rev = await ConfigureEventAsync(shop, 0, now.AddHours(1), now.AddHours(2));
        rev = await ToggleEventAsync(shop, rev, "enable");
        Assert.False(await projection.IsClientEventOpenAsync(account, EventId, shop.Host.Clock.GetUtcNow(), default));
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct))).Rejection);

        // Advance into the open window: 0x006C projects detail-less marker 132.
        shop.Host.Clock.Advance(TimeSpan.FromHours(1));
        var openAt = shop.Host.Clock.GetUtcNow();
        var projected = Assert.Single((await projection.ReadAtAsync(account, openAt, default)).Information, info => info.EventId == EventId);
        Assert.False(projected.HasDetail);
        Assert.True(await projection.IsClientEventOpenAsync(account, EventId, openAt, default));

        // Disabling mid-window immediately refuses even if the client kept the shop open (cached UI).
        rev = await ToggleEventAsync(shop, rev, "disable");
        Assert.DoesNotContain((await projection.ReadAtAsync(account, openAt, default)).Information, info => info.EventId == EventId);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct))).Rejection);
        Assert.Equal(100000, shop.Cera);

        // Re-enable, then advance past EndsAt: expired event immediately closes and refuses.
        _ = await ToggleEventAsync(shop, rev, "enable");
        Assert.True(await projection.IsClientEventOpenAsync(account, EventId, openAt, default));
        shop.Host.Clock.Advance(TimeSpan.FromHours(1));
        var expiredAt = shop.Host.Clock.GetUtcNow();
        Assert.False(await projection.IsClientEventOpenAsync(account, EventId, expiredAt, default));
        Assert.DoesNotContain((await projection.ReadAtAsync(account, expiredAt, default)).Information, info => info.EventId == EventId);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct))).Rejection);
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));
    }

    [SkippableFact]
    public async Task All_three_new_year_gift_boxes_deliver_exact_rewards_contracts_and_online_0044_updates()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        await OpenEventNowAsync(shop);

        // Pre-seed 3 days of OverEquipmentContract (22) to verify 490700700 stacks +7 days cleanly.
        var now = shop.Host.Clock.GetUtcNow();
        var existingEnd = now.AddDays(3).ToUnixTimeSeconds();
        shop.Host.Sql($"INSERT INTO account_premiums(account_id,premium_type,end_time) VALUES(1,22,{existingEnd})");

        // 1) 103944 感恩礼盒 (888 CERA, group 70153)
        await shop.Handle(CeraShopTestContent.Input(CeraShopTestContent.Entry(GratitudeProduct)));
        Assert.Equal(100000 - 888, shop.Cera);
        Assert.Equal(3, shop.Host.Count(10007367));
        Assert.Equal(3, shop.Host.Count(10007368));
        Assert.Equal(10, shop.Host.Count(42));
        Assert.Equal(1, shop.Host.Count(LuckyBagItemId));
        var firstHistory = Assert.Single(shop.Host.Sender.Messages, m => m is CeraPurchaseGroupHistoryMessage);
        var firstFrame = shop.Encode(firstHistory);
        Assert.Equal(0, firstFrame[0]);
        Assert.Equal((ushort)0x0044, BinaryPrimitives.ReadUInt16LittleEndian(firstFrame.AsSpan(1, 2)));
        Assert.Equal("01010009120100", Convert.ToHexString(firstFrame.AsSpan(15)));
        shop.Host.Sender.Messages.Clear();

        // 2) 103945 庆贺礼盒 (1888 CERA, group 70152) — fixed items + four 7-day contracts
        await shop.Handle(CeraShopTestContent.Input(CeraShopTestContent.Entry(CelebrationProduct)));
        Assert.Equal(100000 - 888 - 1888, shop.Cera);
        Assert.Equal(9, shop.Host.Count(10007367));
        Assert.Equal(9, shop.Host.Count(10007368));
        Assert.Equal(3, shop.Host.Count(LuckyBagItemId));
        var premiums = await shop.Host.Services.GetRequiredService<IPremiumServiceDomainService>()
            .For(shop.Host.Session.AccountId).ReadAsync(default);
        Assert.Equal(now.AddDays(10).ToUnixTimeSeconds(), premiums.Single(p => p.PremiumType == 22).ExpiresAtUnixSeconds);
        foreach (var type in new[] { 27, 84, 97 })
            Assert.Equal(now.AddDays(7).ToUnixTimeSeconds(), premiums.Single(p => p.PremiumType == type).ExpiresAtUnixSeconds);
        Assert.Equal(4, shop.Host.Sender.Messages.Count(m => m.GetType().Name == "PremiumGrantedMessage"));
        Assert.Contains(shop.Host.Sender.Messages, m => m.GetType().Name == "PremiumServiceStateMessage");
        var secondHistory = Assert.IsType<CeraPurchaseGroupHistoryMessage>(
            Assert.Single(shop.Host.Sender.Messages, m => m is CeraPurchaseGroupHistoryMessage));
        Assert.True(secondHistory.Clear);
        Assert.Equal([70152, 70153], secondHistory.GroupIds);
        shop.Host.Sender.Messages.Clear();

        // 3) 103946 吉运礼盒 (2888 CERA, group 70151)
        await shop.Handle(CeraShopTestContent.Input(CeraShopTestContent.Entry(FortuneProduct)));
        Assert.Equal(100000 - 888 - 1888 - 2888, shop.Cera);
        Assert.Equal(18, shop.Host.Count(10007367));
        Assert.Equal(18, shop.Host.Count(10007368));
        Assert.Equal(10, shop.Host.Count(15));
        Assert.Equal(6, shop.Host.Count(LuckyBagItemId));
        var thirdHistory = Assert.IsType<CeraPurchaseGroupHistoryMessage>(
            Assert.Single(shop.Host.Sender.Messages, m => m is CeraPurchaseGroupHistoryMessage));
        Assert.True(thirdHistory.Clear);
        Assert.Equal([70151, 70152, 70153], thirdHistory.GroupIds);

        var persisted = await shop.Host.Services.GetRequiredService<ICeraShopPurchaseGroupDomainService>()
            .ReadAsync(shop.Host.Session.AccountId, default);
        Assert.Equal([70151, 70152, 70153], persisted);
    }

    [SkippableFact]
    public async Task New_year_gift_boxes_enforce_cera_only_no_gift_cross_character_limit_and_no_reset_on_event_reopen()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        var rev = await OpenEventNowAsync(shop);

        // CERA-only: token_cera + happy_token_cera cannot pay for any of the three gift boxes.
        shop.Host.Sql("UPDATE accounts SET cera=0, token_cera=50000, happy_token_cera=50000 WHERE account_id=1");
        Assert.Equal(CeraShopRejection.InsufficientFunds, (await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct))).Rejection);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));
        shop.Host.Sql("UPDATE accounts SET cera=100000, token_cera=0, happy_token_cera=0 WHERE account_id=1");

        // No gifting: Header1 = 1 is refused even with a valid recipient on another account.
        shop.Host.Sql("INSERT INTO accounts(account_id,m_id,cera) VALUES(2,'other-acct',100000); INSERT INTO characters(character_id,account_id,name,name_bytes,job,level) VALUES(3,2,'Other',X'4F74686572',0,85);");
        var giftAttempt = await TestGameplay.RunAsync(shop.Host.Services, async () =>
        {
            await using var transaction = shop.Host.Services.GetRequiredService<DomainTransactionScope>().Begin();
            using var footprint = new TestEffectFootprints.Lease(shop.Host.Session);
            var result = await shop.Host.Services.GetRequiredService<ICeraShopDomainService>().PurchaseAsync(
                shop.Host.Session,
                CeraShopTestContent.Input(CeraShopTestContent.Entry(GratitudeProduct)) with
                {
                    Header1 = 1,
                    GiftRecipientName = "Other"u8.ToArray(),
                },
                shop.Host.Clock.GetUtcNow(), footprint, default);
            await transaction.CommitAsync(default);
            return result;
        });
        Assert.Equal(CeraShopRejection.UnsupportedProduct, giftAttempt.Rejection);
        Assert.Equal(100000, shop.Cera);

        // Duplicate cart in one request is refused with no side effects.
        Assert.Equal(CeraShopRejection.PurchaseRestricted,
            (await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct), CeraShopTestContent.Entry(GratitudeProduct))).Rejection);
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));

        // Buy once on character 1, then repeat on character 1 and character 2 of the same account.
        Assert.NotNull((await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct))).Receipt);
        Assert.Equal(100000 - 888, shop.Cera);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct))).Rejection);

        shop.Host.Select(2);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct))).Rejection);
        Assert.Equal(100000 - 888, shop.Cera);

        // Disabling, changing dates, and re-enabling event 132 does NOT reset already-purchased group history.
        rev = await ToggleEventAsync(shop, rev, "disable");
        var now = shop.Host.Clock.GetUtcNow();
        rev = await ConfigureEventAsync(shop, rev, now.AddMinutes(-1), now.AddDays(14));
        _ = await ToggleEventAsync(shop, rev, "enable");
        Assert.Equal(CeraShopRejection.PurchaseRestricted, (await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct))).Rejection);
        Assert.Equal([70153], await shop.Host.Services.GetRequiredService<ICeraShopPurchaseGroupDomainService>()
            .ReadAsync(shop.Host.Session.AccountId, default));

        // Another account remains completely independent.
        Assert.Empty(await shop.Host.Services.GetRequiredService<ICeraShopPurchaseGroupDomainService>()
            .ReadAsync(new(2), default));
    }

    [SkippableFact]
    public async Task Concurrent_purchase_and_late_failure_rollback_never_double_charge_or_double_grant()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        await OpenEventNowAsync(shop);

        // Concurrency: two simultaneous purchases of 103944 yield exactly one success and one charge/grant.
        var barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<CeraShopPurchaseResult> ContendAsync()
        {
            await barrier.Task;
            try
            {
                return await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct));
            }
            catch (CeraShopPurchaseRejectedException rejected)
            {
                return CeraShopPurchaseResult.Refused(rejected.Reason, rejected.Message);
            }
        }
        var t1 = Task.Run(ContendAsync);
        var t2 = Task.Run(ContendAsync);
        barrier.SetResult();
        var results = await Task.WhenAll(t1, t2);
        Assert.Equal(1, results.Count(r => r.Receipt is not null));
        Assert.Equal(1, results.Count(r => r.Rejection is CeraShopRejection.PurchaseRestricted or CeraShopRejection.StateChanged));
        Assert.Equal(100000 - 888, shop.Cera);
        Assert.Equal(3, shop.Host.Count(10007367));
        Assert.Equal(1, shop.Host.Count(LuckyBagItemId));
        Assert.Equal(1, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups WHERE account_id=1 AND group_id=70153"));

        // Late failure rollback on 103945 (mixed items + 4 contracts + purchase group 70152) on a fresh bag.
        using var rollbackShop = new CeraShopFixture(useArchive: true);
        await OpenEventNowAsync(rollbackShop);
        rollbackShop.Host.Sql("CREATE TRIGGER fail_ny_reward BEFORE INSERT ON items BEGIN SELECT RAISE(ABORT,'forced late failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => rollbackShop.Buy(CeraShopTestContent.Entry(CelebrationProduct)));
        Assert.Equal(100000, rollbackShop.Cera);
        Assert.Equal(0, rollbackShop.Host.Scalar("SELECT COUNT(*) FROM account_premiums WHERE account_id=1"));
        Assert.Equal(0, rollbackShop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups WHERE account_id=1 AND group_id=70152"));
        Assert.Equal(0, rollbackShop.Host.Count(LuckyBagItemId));

        // Dropping trigger allows clean retry to succeed once.
        rollbackShop.Host.Sql("DROP TRIGGER fail_ny_reward");
        Assert.NotNull((await rollbackShop.Buy(CeraShopTestContent.Entry(CelebrationProduct))).Receipt);
        Assert.Equal(100000 - 1888, rollbackShop.Cera);
        Assert.Equal(4, rollbackShop.Host.Scalar("SELECT COUNT(*) FROM account_premiums WHERE account_id=1"));
        Assert.Equal(1, rollbackShop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups WHERE account_id=1 AND group_id=70152"));
    }

    [SkippableFact]
    public async Task Non_admitted_purchase_group_656_stays_refused_while_ordinary_0344_and_657_regressions_pass()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        await OpenEventNowAsync(shop);

        // #656 Lethe contract placeholder (117465, tag 99, group 50013) MUST remain refused.
        var lethe = await shop.Buy(CeraShopTestContent.Entry(117465));
        Assert.Equal(CeraShopRejection.UnsupportedProduct, lethe.Rejection);
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));

        // Ordinary product (110000 River Lethe) works and produces no 0x0044 update.
        var ordinary = await shop.Buy(CeraShopTestContent.Entry(110000));
        Assert.NotNull(ordinary.Receipt);
        Assert.Null(ordinary.Receipt.PurchaseGroupIds);
        Assert.Equal(100000 - 3600, shop.Cera);

        // Existing NOTI 0x0344 purchase restriction (101236) continues to work independently of 0x0044.
        var restricted = await shop.Buy(CeraShopTestContent.Entry(101236) with { Selections = [new(2682780, 0, 0)] });
        Assert.NotNull(restricted.Receipt);
        Assert.NotNull(restricted.Receipt.PurchaseRestrictions);
        Assert.Null(restricted.Receipt.PurchaseGroupIds);
        Assert.Equal(1, shop.Host.Scalar("SELECT COUNT(*) FROM character_purchase_restrictions WHERE character_id=1 AND restriction_id=32"));
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));

        // #657 pet sealing capsule (102237, tag 0, group 70052) keeps its own CreaturesRegistration admission independently of event 132.
        var capsule = await shop.Buy(CeraShopTestContent.Entry(102237));
        Assert.NotNull(capsule.Receipt);
        Assert.Equal([70052], capsule.Receipt.PurchaseGroupIds);
        Assert.Equal(1, shop.Host.Count(2683241));
    }

    [SkippableFact]
    public async Task Lucky_bag_490700702_opens_without_keys_prepares_all_eleven_rewards_and_preserves_seria_luck()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        var content = shop.Host.Services.GetRequiredService<IPackageOpeningDefinitionSource>();
        var definition = await content.GetAsync(LuckyBagItemId, default);
        Assert.NotNull(definition);
        Assert.Empty(definition.Diagnostics);
        Assert.Equal(OpeningPackageKind.MagicBox, definition.Kind);
        Assert.Equal((1, 0, 0), (definition.SourceCount, definition.MaterialItemId, definition.MaterialCount));
        Assert.False(definition.UsesSeriaLuck);

        var rows = Assert.Single(definition.Pools).Choices;
        Assert.Equal(11, rows.Length);
        Assert.Equal([400330031, 400330032, 490700695, 490700696, 490700697, 490700698],
            rows.Where(r => r.Reward.Announce).Select(r => r.Reward.ItemId).Order().ToArray());
        Assert.Equal([15, 15, 42, 42, 2660671],
            rows.Where(r => !r.Reward.Announce).Select(r => r.Reward.ItemId).Order().ToArray());

        // Every one of the 11 declared reward rows prepares cleanly without diagnostics.
        var prepared = await shop.Host.Services.GetRequiredService<IPackageOpeningRuleService>()
            .PrepareAsync(rows.Select(r => r.Reward).ToArray(), shop.Host.Clock.GetUtcNow(), default);
        Assert.Equal(11, prepared.Length);

        // Set seria_luck_value = 8 (1 away from Seria's 9th lucky bonus) and open single + batch with zero hammers.
        shop.Host.Sql("UPDATE accounts SET seria_luck_value=8 WHERE account_id=1");
        await shop.Host.Seed(66, LuckyBagItemId, 6);
        Assert.Equal(0, shop.Host.Count(10007367));

        var single = await OpeningDomainTestDriver.Box(shop.Host, shop.Host.Session, new(4, 66, LuckyBagItemId, -1, -1, 1));
        Assert.NotNull(single.Receipt);
        Assert.Equal(5, shop.Host.Count(LuckyBagItemId));
        Assert.Single(single.Primary);
        Assert.Empty(single.Bonus);
        Assert.Equal(8, shop.Host.Scalar("SELECT seria_luck_value FROM accounts WHERE account_id=1"));

        var batch = await OpeningDomainTestDriver.Box(shop.Host, shop.Host.Session, new(4, 66, LuckyBagItemId, -1, -1, 5));
        Assert.NotNull(batch.Receipt);
        Assert.Equal(0, shop.Host.Count(LuckyBagItemId));
        Assert.NotEmpty(batch.Primary);
        Assert.Empty(batch.Bonus);
        Assert.Equal(8, shop.Host.Scalar("SELECT seria_luck_value FROM accounts WHERE account_id=1"));
    }

    [SkippableFact]
    public async Task Session_entry_participant_syncs_empty_and_populated_0044_for_character_switch_and_relog()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        await OpenEventNowAsync(shop);

        var participant = Assert.Single(shop.Host.Services.GetServices<ISessionEntryParticipant>(),
            p => p is CeraPurchaseGroupEntryParticipant);

        // Fresh account entry emits clear=1, count=0 (01 00 00) to flush client global vector.
        var emptyFrames = new RecordingFrames();
        await participant.EnterAsync(new EntryContext(shop.Host.Session, emptyFrames, sendsTrailingFrames: true), default);
        var initial = Assert.IsType<CeraPurchaseGroupHistoryMessage>(Assert.Single(emptyFrames.Messages));
        Assert.True(initial.Clear);
        Assert.Empty(initial.GroupIds);
        Assert.Equal("010000", Convert.ToHexString(shop.Encode(initial).AsSpan(15)));

        // Buy 103944 and 103946 on character 1, then switch to character 2 and re-enter: 0x0044 carries [70151, 70153].
        Assert.NotNull((await shop.Buy(CeraShopTestContent.Entry(GratitudeProduct))).Receipt);
        Assert.NotNull((await shop.Buy(CeraShopTestContent.Entry(FortuneProduct))).Receipt);
        shop.Host.Select(2);

        var populatedFrames = new RecordingFrames();
        await participant.EnterAsync(new EntryContext(shop.Host.Session, populatedFrames, sendsTrailingFrames: true), default);
        var synced = Assert.IsType<CeraPurchaseGroupHistoryMessage>(Assert.Single(populatedFrames.Messages));
        Assert.True(synced.Clear);
        Assert.Equal([70151, 70153], synced.GroupIds);
    }

    [Fact]
    public async Task Purchase_group_admission_is_owned_by_registered_feature_participants_and_rejects_duplicate_owners()
    {
        var content = new CeraShopTestContent();
        content.Products[GratitudeProduct] = content.Products[110000] with
        {
            ProductId = GratitudeProduct,
            EventTag = 100,
            PurchaseGroupId = 70153,
            BuyOnlyCera = true,
            GiftDisallowed = true,
        };
        var withoutFeature = new Dfo.Server.Application.Inventory.CeraShopRuleService(content,
            new Dfo.Server.Application.Inventory.ItemPlacementRuleService(content, TestRequired.Absent<IEquipmentSlotDefinitionSource>()),
            new Dfo.Server.Application.Inventory.ItemArrivalRuleService(), new Dfo.Server.Application.Accounts.AccountWalletRuleService(),
            TestRequired.Absent<IInventoryExpansionDefinitionSource>(), TestRequired.NoExpiration,
            TestRequired.Absent<IServiceItemRewardRuleService>((_, _) => ValueTask.FromResult(false)),
            Dfo.Server.Application.Inventory.CeraShopParticipants.Empty,
            Dfo.Server.Application.PremiumContracts.PremiumContractsRegistration.BuiltIn,
            TestRequired.Absent<IPackageOpeningRuleService>());

        var refused = await withoutFeature.QuoteAsync(
            CeraShopTestContent.Input(CeraShopTestContent.Entry(GratitudeProduct)), 85, CeraShopTestContent.Now, 1, default);
        Assert.Equal(CeraShopRejection.UnsupportedProduct, refused.Rejection);

        var services = new ServiceCollection();
        Dfo.Server.Application.Inventory.CeraShopParticipantRegistration.AddCeraShopPurchaseGroupParticipant(services, "OwnerA", [70153], _ => (true, EventId));
        Dfo.Server.Application.Inventory.CeraShopParticipantRegistration.AddCeraShopPurchaseGroupParticipant(services, "OwnerB", [70153], _ => (true, EventId));
        var duplicates = services.BuildServiceProvider().GetServices<Dfo.Server.Application.Inventory.ICeraShopPurchaseGroupParticipant>();
        Assert.Throws<InvalidOperationException>(() => new Dfo.Server.Application.Inventory.CeraShopParticipants(duplicates));
    }

    private sealed class RecordingFrames : ISessionEntryFrames
    {
        public List<IGameServerMessage> Messages { get; } = [];
        public ValueTask RegisterAsync(IGameServerMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return ValueTask.CompletedTask;
        }
        public ValueTask RegisterExplicitAsync(GameExplicitMessageDelivery delivery, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public ValueTask NotifyAsync<TNotification>(Dfo.Server.Abstractions.Notifications.NotificationAudience audience,
            TNotification notification, CancellationToken cancellationToken)
            where TNotification : class, Dfo.Server.Abstractions.Notifications.INotification<TNotification> =>
            throw new NotSupportedException();
    }

    private sealed class EntryContext(SelectedSessionIdentity session, ISessionEntryFrames frames, bool sendsTrailingFrames)
        : ISessionEntryContext
    {
        public NetworkConnectionContext Connection => throw new NotSupportedException();
        public AccountId Account => Session.AccountId;
        public ushort RosterIndex => 0;
        public Dfo.Server.Data.Channel.ChannelEntryIdentity Channel => throw new NotSupportedException();
        public SelectedSessionIdentity Session { get; } = session;
        public bool SendsTrailingFrames { get; } = sendsTrailingFrames;
        public Dfo.Server.Data.Characters.ActiveCharacterState Character => throw new NotSupportedException();
        public Dfo.Server.Data.Game.SelectCharacterResult Snapshot => throw new NotSupportedException();
        public Dfo.Server.Protocol.Game.SelectCharacter.PublishedSelectedCharacterSession Publication => throw new NotSupportedException();
        public ISessionEntryFrames Frames { get; } = frames;
        public IGameCommandOutbox Outbox => throw new NotSupportedException();
        public Dfo.Server.Abstractions.DomainEvents.ICommandProjections Projections => throw new NotSupportedException();
        public void ReplaceCharacter(Dfo.Server.Data.Characters.ActiveCharacterState character) => throw new NotSupportedException();
        public void Replace(Dfo.Server.Data.Game.SelectCharacterResult snapshot) => throw new NotSupportedException();
        public void SkipRosterRefresh() => throw new NotSupportedException();
        public void DemandCurrent() { }
        public void Refuse(SessionEntryRefusal refusal) => throw new NotSupportedException();
        public void Decline(Exception cause) => throw new NotSupportedException();
        public void Then(ISessionEntryStep next) => throw new NotSupportedException();
    }
}
