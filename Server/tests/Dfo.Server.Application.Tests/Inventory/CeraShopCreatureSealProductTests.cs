using System.Buffers.Binary;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Game;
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

public sealed class CeraShopCreatureSealProductTests
{
    [SkippableFact]
    public async Task CeraShop_102237_self_purchase_charges_once_per_account_emits_noti_0044_and_blocks_gift_and_duplicates()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        shop.Host.Sql("INSERT INTO accounts(account_id,m_id,cera) VALUES(2,'other',100000); INSERT INTO characters(character_id,account_id,name,job,level,slot_index) VALUES(3,2,'gift3',12,85,0); INSERT INTO character_stats(character_id,carried_gold) VALUES(3,100000);");

        var entry = CeraShopTestContent.Entry(102237);

        // 1. Gift purchase of 102237 must be rejected with zero Cera deducted and no mail sent.
        var giftInput = new CeraShopPurchaseInput(0, 1, 0, [entry]) { GiftRecipientName = "gift3"u8.ToArray() };
        await shop.Handle(giftInput);
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));
        Assert.Empty(await TestUseCase.Mailbox(shop.Host.Services).InboxAsync(new(3)));

        // 2. Duplicate 102237 in the same cart must be rejected with zero Cera deducted.
        var duplicate = await shop.Buy(entry, entry);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, duplicate.Rejection);
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));

        // 3. Self-purchase succeeds, charges 9,800 Cera, delivers 2683241, records group 70052, and emits NOTI 0x0044.
        shop.Host.Sender.Messages.Clear();
        await shop.Handle(CeraShopTestContent.Input(entry));
        Assert.Equal(90200, shop.Cera);
        Assert.Equal(1, shop.Host.Count(2683241));
        Assert.Equal(1, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups WHERE account_id=1 AND group_id=70052"));

        var noti0044 = Assert.Single(shop.Host.Sender.Messages.OfType<CeraPurchaseGroupHistoryMessage>());
        Assert.True(noti0044.Clear);
        Assert.Equal([70052], noti0044.GroupIds);
        var wire = shop.Encode(noti0044);
        Assert.Equal((byte)0x00, wire[0]);
        Assert.Equal((ushort)0x0044, BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(1, 2)));
        Assert.Equal((byte)1, wire[15]);
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(wire.AsSpan(16, 2)));
        Assert.Equal(70052u, BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(18, 4)));

        // 4. Repeat purchase on same character is refused with zero Cera deducted.
        var repeatSame = await shop.Buy(entry);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, repeatSame.Rejection);
        Assert.Equal(90200, shop.Cera);
        Assert.Equal(1, shop.Host.Count(2683241));

        // 5. Repeat purchase on sibling character of same account is also refused.
        shop.Host.Select(2);
        var repeatSibling = await shop.Buy(entry);
        Assert.Equal(CeraShopRejection.PurchaseRestricted, repeatSibling.Rejection);
        Assert.Equal(90200, shop.Cera);

        // 6. Another account has no purchase history for group 70052.
        var otherGroups = await shop.Host.Services.GetRequiredService<ICeraShopPurchaseGroupDomainService>()
            .ReadAsync(new(2), default);
        Assert.Empty(otherGroups);
    }

    [SkippableFact]
    public async Task CeraShop_102237_rejects_full_bag_insufficient_funds_and_rolls_back_on_late_failure()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        var entry = CeraShopTestContent.Entry(102237);

        // Insufficient funds: no Cera spent, group 70052 not recorded.
        shop.Host.Sql("UPDATE accounts SET cera=9799 WHERE account_id=1");
        Assert.Equal(CeraShopRejection.InsufficientFunds, (await shop.Buy(entry)).Rejection);
        Assert.Equal(9799, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));

        // Forced late item write failure: rolls back Cera deduction AND group 70052 recording.
        shop.Host.Sql("UPDATE accounts SET cera=100000 WHERE account_id=1");
        shop.Host.Sql("CREATE TRIGGER fail_capsule_tool BEFORE INSERT ON items BEGIN SELECT RAISE(ABORT,'forced late failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => shop.Buy(entry));
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));
        Assert.Equal(0, shop.Host.Count(2683241));
        shop.Host.Sql("DROP TRIGGER fail_capsule_tool");

        // After clearing the fault, purchase succeeds cleanly.
        var ok = await shop.Buy(entry);
        Assert.NotNull(ok.Receipt);
        Assert.Equal(90200, shop.Cera);
        Assert.Equal(1, shop.Host.Count(2683241));
        Assert.Equal(1, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups WHERE account_id=1 AND group_id=70052"));
    }

    [SkippableFact]
    public async Task CeraShop_issue_658_when_closed_and_656_products_stay_refused_with_zero_charge()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);

        foreach (var newYearId in new[] { 103944, 103945, 103946 })
        {
            var result = await shop.Buy(CeraShopTestContent.Entry(newYearId));
            Assert.Equal(CeraShopRejection.PurchaseRestricted, result.Rejection);
        }
        var lethe = await shop.Buy(CeraShopTestContent.Entry(117465));
        Assert.Equal(CeraShopRejection.UnsupportedProduct, lethe.Rejection);
        Assert.Equal(100000, shop.Cera);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM account_cera_purchase_groups"));
    }

    [Fact]
    public async Task Entry_participant_emits_noti_0044_with_empty_clear_frame_and_recorded_purchase_groups()
    {
        using var shop = new CeraShopFixture();
        var participant = shop.Host.Services.GetServices<ISessionEntryParticipant>()
            .OfType<CeraPurchaseGroupEntryParticipant>()
            .Single();
        Assert.Same(SessionEntrySlots.BatchTail, participant.Slot);

        var emptyMessages = new List<IGameServerMessage>();
        await participant.EnterAsync(EntryContext(shop.Host.Session, emptyMessages), default);
        var emptyMessage = Assert.IsType<CeraPurchaseGroupHistoryMessage>(Assert.Single(emptyMessages));
        Assert.True(emptyMessage.Clear);
        Assert.Empty(emptyMessage.GroupIds);

        shop.Host.Sql("INSERT INTO account_cera_purchase_groups(account_id, group_id, purchased_at) VALUES(1, 70052, 1734000000)");
        var populatedMessages = new List<IGameServerMessage>();
        await participant.EnterAsync(EntryContext(shop.Host.Session, populatedMessages), default);
        var message = Assert.IsType<CeraPurchaseGroupHistoryMessage>(Assert.Single(populatedMessages));
        Assert.True(message.Clear);
        Assert.Equal([70052], message.GroupIds);
    }

    private static ISessionEntryContext EntryContext(SelectedSessionIdentity session, List<IGameServerMessage> messages)
    {
        var frames = TestRequired.Absent<ISessionEntryFrames>((method, args) =>
        {
            if (method.Name == nameof(ISessionEntryFrames.RegisterAsync))
            {
                messages.Add((IGameServerMessage)args![0]!);
                return ValueTask.CompletedTask;
            }
            if (method.Name == nameof(ISessionEntryFrames.RegisterExplicitAsync))
            {
                messages.AddRange(((GameExplicitMessageDelivery)args![0]!).RequiredDirectMessages);
                return ValueTask.CompletedTask;
            }
            return null;
        });
        return TestRequired.Absent<ISessionEntryContext>((method, _) => method.Name switch
        {
            "get_Session" => session,
            "get_Frames" => frames,
            _ => null,
        });
    }
}
