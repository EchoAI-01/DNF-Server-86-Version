using System.Buffers.Binary;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Guilds;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Mail;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.PrivateStore;
using Dfo.Server.Abstractions.Trade;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Application.Tests.Support;
using Dfo.Server.Application.Trade;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Application.Users;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Guilds;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Mail;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.Creatures;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Dfo.Server.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Tests.Creatures;

public sealed class CreatureSealEndToEndTests
{
    private const int NormalSealTool = 2683241;
    private const int SacredSealTool = 2683804;
    private const int NormalEgg = 63143;
    private const int NormalHatched = 63144;
    private const int NormalCapsule = 10002395;
    private const int PackageEgg = 63085;
    private const int PackageCapsule = 1007143;
    private const int PackageHatchedOnly = 100330962;
    private const int PackageHatchedOnlyCapsule = 1007168;
    private const int UnsealableWithNormalTool = PackageEgg;
    private const int LimitedStack = 2600001;

    [SkippableFact]
    public async Task Normal_and_sacred_seal_tools_seal_supported_creatures_atomically_and_persist_across_reload()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);

        await SeedToolAsync(shop, 0, NormalSealTool, count: 3);
        await SeedToolAsync(shop, 1, SacredSealTool, count: 2);
        await SeedCreatureAsync(shop, BusinessInventorySpace.CreatureInventory, 0, NormalEgg);
        await SeedCreatureAsync(shop, BusinessInventorySpace.CreatureInventory, 1, NormalHatched);
        await SeedCreatureAsync(shop, BusinessInventorySpace.CreatureInventory, 2, PackageEgg);
        await SeedCreatureAsync(shop, BusinessInventorySpace.CreatureInventory, 3, PackageHatchedOnly);

        // 1. Normal tool seals normal egg (63143 -> 10002395 with Attribute 0x20).
        var eggSeal = await SealAsync(shop, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.CreatureInventory, 0), NormalEgg);
        Assert.True(eggSeal.Succeeded);
        Assert.Equal(NormalCapsule, eggSeal.Receipt!.CapsuleItemId);
        Assert.Equal(2, eggSeal.Receipt.RemainingTools);
        Assert.Equal((byte)0x20, eggSeal.Receipt.CapsuleAfter.Attribute);

        // 2. Normal tool seals hatched form (63144 -> 10002395 with Attribute 0x20).
        var hatchedSeal = await SealAsync(shop, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.CreatureInventory, 1), NormalHatched);
        Assert.True(hatchedSeal.Succeeded);
        Assert.Equal(NormalCapsule, hatchedSeal.Receipt!.CapsuleItemId);
        Assert.Equal(1, hatchedSeal.Receipt.RemainingTools);
        Assert.Equal((byte)0x20, hatchedSeal.Receipt.CapsuleAfter.Attribute);

        // 3. Normal tool refuses package-only creature (63085) without consuming tool or removing pet.
        var wrongTool = await SealAsync(shop, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.CreatureInventory, 2), PackageEgg);
        Assert.Equal(CreatureSealRejection.UnsupportedCreature, wrongTool.Rejection);

        // 4. Sacred tool seals package egg (63085 -> 1007143) and hatched-only creature (100330962 -> 1007168).
        var pkgEggSeal = await SealAsync(shop, new(BusinessInventorySpace.Consumable, 1), new(BusinessInventorySpace.CreatureInventory, 2), PackageEgg);
        Assert.True(pkgEggSeal.Succeeded);
        Assert.Equal(PackageCapsule, pkgEggSeal.Receipt!.CapsuleItemId);
        Assert.Equal((byte)0x20, pkgEggSeal.Receipt.CapsuleAfter.Attribute);

        var pkgHatchedSeal = await SealAsync(shop, new(BusinessInventorySpace.Consumable, 1), new(BusinessInventorySpace.CreatureInventory, 3), PackageHatchedOnly);
        Assert.True(pkgHatchedSeal.Succeeded);
        Assert.Equal(PackageHatchedOnlyCapsule, pkgHatchedSeal.Receipt!.CapsuleItemId);
        Assert.Equal(0, pkgHatchedSeal.Receipt.RemainingTools);
        Assert.Equal((byte)0x20, pkgHatchedSeal.Receipt.CapsuleAfter.Attribute);

        // 5. Duplicate request on already-emptied pet slot fails cleanly with zero extra tool deduction.
        var duplicate = await SealAsync(shop, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.CreatureInventory, 0), NormalEgg);
        Assert.Equal(CreatureSealRejection.InvalidCreature, duplicate.Rejection);

        // 6. Fresh inventory reload confirms persisted tools, removed pets, and trade-limited capsules.
        var reloaded = await shop.Host.Services.GetRequiredService<ICharacterInventoryEntryDomainService>()
            .LoadAsync(new(1), new(1), default);
        var main = reloaded.Containers.Single(c => c.ContainerType == InventoryContainerType.Main).Items;
        var pet = reloaded.Containers.Single(c => c.ContainerType == InventoryContainerType.Pet).Items;
        Assert.Empty(pet);
        Assert.Equal(1, main.Single(i => i.Core.ItemId == NormalSealTool).Core.Value);
        Assert.DoesNotContain(main, i => i.Core.ItemId == SacredSealTool);
        Assert.Equal(2, main.Count(i => i.Core.ItemId == NormalCapsule && i.Core.Attribute == 0x20));
        Assert.Single(main, i => i.Core.ItemId == PackageCapsule && i.Core.Attribute == 0x20);
        Assert.Single(main, i => i.Core.ItemId == PackageHatchedOnlyCapsule && i.Core.Attribute == 0x20);
    }

    [SkippableFact]
    public async Task Sealing_rejects_equipped_locked_expired_full_bag_and_rolls_back_cleanly_while_last_tool_reuses_its_slot()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        var now = shop.Host.Clock.GetUtcNow();

        await SeedToolAsync(shop, 0, NormalSealTool, count: 2);
        await SeedToolAsync(shop, 1, NormalSealTool, count: 1, lockId: 7);
        await SeedToolAsync(shop, 2, NormalSealTool, count: 1, expireTime: (int)now.AddSeconds(-10).ToUnixTimeSeconds());

        // Equipped creature in WornCreature slot cannot be sealed.
        await SeedCreatureAsync(shop, BusinessInventorySpace.WornCreature, 0, NormalEgg);
        var equippedRefusal = await SealAsync(shop, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.WornCreature, 0), NormalEgg);
        Assert.Equal(CreatureSealRejection.EquippedCreature, equippedRefusal.Rejection);

        // Locked creature & expired creature & unsupported creature (package-only pet with normal tool).
        await SeedCreatureAsync(shop, BusinessInventorySpace.CreatureInventory, 0, NormalEgg, lockId: 9);
        await SeedCreatureAsync(shop, BusinessInventorySpace.CreatureInventory, 1, NormalEgg, expireTime: (int)now.AddSeconds(-5).ToUnixTimeSeconds());
        await SeedCreatureAsync(shop, BusinessInventorySpace.CreatureInventory, 2, UnsealableWithNormalTool);
        await SeedCreatureAsync(shop, BusinessInventorySpace.CreatureInventory, 3, NormalEgg);

        Assert.Equal(CreatureSealRejection.Locked, (await SealAsync(shop, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.CreatureInventory, 0), NormalEgg)).Rejection);
        Assert.Equal(CreatureSealRejection.Locked, (await SealAsync(shop, new(BusinessInventorySpace.Consumable, 1), new(BusinessInventorySpace.CreatureInventory, 3), NormalEgg)).Rejection);
        Assert.Equal(CreatureSealRejection.Expired, (await SealAsync(shop, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.CreatureInventory, 1), NormalEgg)).Rejection);
        Assert.Equal(CreatureSealRejection.Expired, (await SealAsync(shop, new(BusinessInventorySpace.Consumable, 2), new(BusinessInventorySpace.CreatureInventory, 3), NormalEgg)).Rejection);
        Assert.Equal(CreatureSealRejection.UnsupportedCreature, (await SealAsync(shop, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.CreatureInventory, 2), UnsealableWithNormalTool)).Rejection);

        // Forced DB failure during capsule creation rolls back tool and creature removal.
        shop.Host.Sql("CREATE TRIGGER fail_seal_capsule BEFORE INSERT ON items BEGIN SELECT RAISE(ABORT,'forced seal failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => SealAsync(shop, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.CreatureInventory, 3), NormalEgg));
        shop.Host.Sql("DROP TRIGGER fail_seal_capsule");
        Assert.Equal(2, (await GetSlotAsync(shop, new(BusinessInventorySpace.Consumable, 0)))!.Count);
        Assert.NotNull(await GetSlotAsync(shop, new(BusinessInventorySpace.CreatureInventory, 3)));

        // Fill all remaining open Consumable slots (default open count is 32 -> slots 0..31).
        for (var i = 3; i < 32; i++)
            await SeedToolAsync(shop, i, 2600001, count: 1);

        // With full Consumable bag and tool count == 2, sealing fails with NoSpace and mutates nothing.
        var fullRefusal = await SealAsync(shop, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.CreatureInventory, 3), NormalEgg);
        Assert.Equal(CreatureSealRejection.NoSpace, fullRefusal.Rejection);
        Assert.Equal(2, (await GetSlotAsync(shop, new(BusinessInventorySpace.Consumable, 0)))!.Count);
        Assert.NotNull(await GetSlotAsync(shop, new(BusinessInventorySpace.CreatureInventory, 3)));

        // Replace slot 3 with a single normal seal tool (count == 1): consuming it vacates slot 3 for the capsule!
        await ClearSlotAsync(shop, new(BusinessInventorySpace.Consumable, 3));
        await SeedToolAsync(shop, 3, NormalSealTool, count: 1);
        var lastToolOutcome = await SealAsync(shop, new(BusinessInventorySpace.Consumable, 3), new(BusinessInventorySpace.CreatureInventory, 3), NormalEgg);
        Assert.True(lastToolOutcome.Succeeded);
        Assert.Equal(new BusinessSlot(BusinessInventorySpace.Consumable, 3), lastToolOutcome.Receipt!.CapsuleSlot);
        Assert.Equal(0, lastToolOutcome.Receipt.RemainingTools);
        Assert.Equal(NormalCapsule, (await GetSlotAsync(shop, new(BusinessInventorySpace.Consumable, 3)))!.ItemId);
        Assert.Null(await GetSlotAsync(shop, new(BusinessInventorySpace.CreatureInventory, 3)));
    }

    [SkippableFact]
    public async Task Wire_cmd_03dc_executes_seal_and_emits_ack_inventory_updates_and_creature_list()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        await SeedToolAsync(shop, 0, NormalSealTool, count: 2);
        await SeedCreatureAsync(shop, BusinessInventorySpace.CreatureInventory, 0, NormalEgg);

        var body = new byte[22];
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(14), 0); // pet wire slot 0
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(16), NormalEgg);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(20), 65); // Consumable[0] == wire slot 65

        var reg = shop.Host.Services.GetServices<GameMessageDecoderRegistration>().Single(d => d.Selector == 1 && d.Type == 0x03DC);
        var decoded = ((IGameMessageDecoder)shop.Host.Services.GetRequiredService(reg.DecoderType))
            .Decode(new GameMessageMetadata(1, 0x03DC, 0, 1), body)!;
        shop.Host.Sender.Messages.Clear();
        await shop.Host.Services.GetRequiredService<INetworkMessageDispatcher>()
            .DispatchAsync(new(shop.Host.Connection), decoded, default);

        var ack = Assert.Single(shop.Host.Sender.Messages.OfType<SealCreatureResponse>());
        Assert.True(ack.Accepted);
        Assert.Equal(0, ack.Result);
        Assert.Equal(1, ack.RemainingTools);
        Assert.Equal((short)0, ack.PetWireSlot);
        Assert.Equal((short)65, ack.ToolWireSlot);
        Assert.Contains(shop.Host.Sender.Messages, m => m is InventoryDeltaMessage);
        Assert.Contains(shop.Host.Sender.Messages, m => m is CreatureListMessage);
    }

    [SkippableFact]
    public async Task Capsule_enforces_one_time_trade_mail_auction_private_store_cargo_guild_warehouse_and_opens_into_egg()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = new CeraShopFixture(useArchive: true);
        // Add second account (account 2, character 3) for cross-account transfers and opening.
        shop.Host.Sql("INSERT INTO accounts(account_id,m_id,cera) VALUES(2,'buyer',100000); INSERT INTO characters(character_id,account_id,name,job,level,slot_index) VALUES(3,2,'buyer3',12,85,0); INSERT INTO character_stats(character_id,carried_gold) VALUES(3,500000);");
        RegisterContainers(shop, new AccountId(1), new CharacterId(1), includeCargo: true);
        RegisterContainers(shop, new AccountId(1), new CharacterId(2), includeCargo: false);
        RegisterContainers(shop, new AccountId(2), new CharacterId(3), includeCargo: false);

        // --- A. Account Cargo & Personal Cargo rules ---
        await SeedCapsuleAsync(shop, new CharacterId(1), 0, NormalCapsule, attribute: 0x20);
        await SeedCapsuleAsync(shop, new CharacterId(1), 1, NormalCapsule, attribute: 0x00);
        var cargo = shop.Host.Services.GetRequiredService<ICargoTransferDomainService>();
        var accountCargoFull = await RunTxAsync(shop, () => cargo.MoveAsync(
            shop.Host.Session, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.AccountCargo, 0), 1, default));
        Assert.IsType<ItemMoveOutcome.Refused>(accountCargoFull);
        var accountCargoSpent = await RunTxAsync(shop, () => cargo.MoveAsync(
            shop.Host.Session, new(BusinessInventorySpace.Consumable, 1), new(BusinessInventorySpace.AccountCargo, 0), 1, default));
        Assert.IsType<ItemMoveOutcome.Refused>(accountCargoSpent);
        // Personal cargo is allowed.
        var personalCargoMove = await RunTxAsync(shop, () => cargo.MoveAsync(
            shop.Host.Session, new(BusinessInventorySpace.Consumable, 0), new(BusinessInventorySpace.PersonalCargo, 0), 1, default));
        Assert.IsType<ItemMoveOutcome.Moved>(personalCargoMove);
        // Move it back out of personal cargo preserving 0x20.
        var backFromPersonal = await RunTxAsync(shop, () => cargo.MoveAsync(
            shop.Host.Session, new(BusinessInventorySpace.PersonalCargo, 0), new(BusinessInventorySpace.Consumable, 0), 1, default));
        Assert.IsType<ItemMoveOutcome.Moved>(backFromPersonal);
        Assert.Equal((byte)0x20, (await GetSlotAsync(shop, new(BusinessInventorySpace.Consumable, 0)))!.Snapshot.Attribute);

        // --- B. Guild Warehouse refuses depositing trade-limited capsule (both 0x20 and 0x00) ---
        var mailRules = shop.Host.Services.GetRequiredService<IMailItemRuleService>();
        var send0x20 = await mailRules.CanSendAsync((await GetSlotAsync(shop, new(BusinessInventorySpace.Consumable, 0)))!.Snapshot, false, default);
        Assert.True(send0x20.Allowed);
        Assert.Equal((byte)0x00, send0x20.TransferredAttribute);

        // --- C. Mail (cross-account AND same-account) consumes 1 trade (0x20 -> 0x00), then blocks resend ---
        var mailSend = shop.Host.Services.GetRequiredService<IMailboxSendDomainService>();
        var mailbox = TestUseCase.Mailbox(shop.Host.Services);
        await RunTxAsync(shop, () => mailSend.SendAsync(new(1), new PlayerMailRequest("buyer3"u8.ToArray(), 0, "one trade",
            [new MailSendSelection(new(BusinessInventorySpace.Consumable, 0), NormalCapsule, 1)]), default));
        var inboxBuyer = await mailbox.InboxAsync(new(3));
        var attBuyer = Assert.Single(Assert.Single(inboxBuyer).Attachments);
        var claimBuyer = await RunTxAsync(shop, () => shop.Host.Services.GetRequiredService<IMailboxDomainService>().ClaimAsync(new(3), attBuyer.Id, default));
        var buyerSlot = Assert.Single(claimBuyer.Changes, c => c.ItemId == NormalCapsule && c.Slot is not null).Slot!.Value;
        var buyerCapsule = await GetSlotAsync(shop, new CharacterId(3), buyerSlot);
        Assert.NotNull(buyerCapsule);
        Assert.Equal(NormalCapsule, buyerCapsule.ItemId);
        Assert.Equal((byte)0x00, buyerCapsule.Snapshot.Attribute);

        // Claimed 0x00 capsule cannot be mailed again (neither cross-account nor same-account).
        await Assert.ThrowsAsync<MailException>(() => RunTxAsync(shop, () => mailSend.SendAsync(new(3), new PlayerMailRequest("shop1"u8.ToArray(), 0, "nope",
            [new MailSendSelection(buyerSlot, NormalCapsule, 1)]), default)));

        // Same-account mail also consumes 1 trade (0x20 -> 0x00).
        await SeedCapsuleAsync(shop, new CharacterId(1), 2, NormalCapsule, attribute: 0x20);
        await RunTxAsync(shop, () => mailSend.SendAsync(new(1), new PlayerMailRequest("shop2"u8.ToArray(), 0, "same account",
            [new MailSendSelection(new(BusinessInventorySpace.Consumable, 2), NormalCapsule, 1)]), default));
        var attSibling = Assert.Single(Assert.Single(await mailbox.InboxAsync(new(2))).Attachments);
        var claimSibling = await RunTxAsync(shop, () => shop.Host.Services.GetRequiredService<IMailboxDomainService>().ClaimAsync(new(2), attSibling.Id, default));
        var siblingSlot = Assert.Single(claimSibling.Changes, c => c.ItemId == NormalCapsule && c.Slot is not null).Slot!.Value;
        var siblingCapsule = await GetSlotAsync(shop, new CharacterId(2), siblingSlot);
        Assert.NotNull(siblingCapsule);
        Assert.Equal((byte)0x00, siblingCapsule.Snapshot.Attribute);

        // --- D. Direct 1:1 trade consumes 1 trade (0x20 -> 0x00) and refuses 0x00 ---
        var tradeRules = shop.Host.Services.GetRequiredService<IPlayerTradeItemRuleService>();
        Assert.False((await tradeRules.CanTradeAsync(buyerCapsule.Snapshot, BusinessInventorySpace.Consumable, shop.Host.Clock.GetUtcNow(), default)).Allowed);
        await SeedCapsuleAsync(shop, new CharacterId(1), 3, NormalCapsule, attribute: 0x20);
        var tradableCap = (await GetSlotAsync(shop, new(BusinessInventorySpace.Consumable, 3)))!.Snapshot;
        var tradeDecision = await tradeRules.CanTradeAsync(tradableCap, BusinessInventorySpace.Consumable, shop.Host.Clock.GetUtcNow(), default);
        Assert.True(tradeDecision.Allowed);
        Assert.Equal((byte)0x00, tradeDecision.TransferredAttribute);

        // --- E. Auction: cancel & expiry preserve 0x20; buyout consumes 0x20 -> 0x00; 0x00 cannot be listed ---
        var auction = shop.Host.Services.GetRequiredService<IAuctionHouseDomainService>();
        // 0x00 capsule cannot be listed.
        var listZeroEx = await Assert.ThrowsAsync<AuctionRefusedException>(() => RunTxAsync(shop, () => auction.ListAsync(new(1), new AuctionListingRequest(
            AuctionMarket.Items,
            new AuctionLotSource.CarriedItem(new(BusinessInventorySpace.Consumable, 1), NormalCapsule, 1),
            new AuctionPricing(null, 5000, 5000)), default)));
        Assert.Equal(AuctionRefusal.NotEligible, listZeroEx.Refusal);

        // List 0x20 capsule & cancel -> returned with 0x20 preserved.
        var listCancel = await RunTxAsync(shop, () => auction.ListAsync(new(1), new AuctionListingRequest(
            AuctionMarket.Items,
            new AuctionLotSource.CarriedItem(new(BusinessInventorySpace.Consumable, 3), NormalCapsule, 1),
            new AuctionPricing(null, 5000, 5000)), default));
        Assert.True(listCancel.Succeeded);
        await RunTxAsync(shop, () => auction.CancelAsync(new(1), AuctionMarket.Items, listCancel.Receipt!.Listing, default));
        var cancelMail = (await mailbox.InboxAsync(new(1))).Last();
        var claimCancel = await RunTxAsync(shop, () => shop.Host.Services.GetRequiredService<IMailboxDomainService>().ClaimAsync(new(1), Assert.Single(cancelMail.Attachments).Id, default));
        var cancelSlot = Assert.Single(claimCancel.Changes, c => c.ItemId == NormalCapsule && c.Slot is not null).Slot!.Value;
        var returnedAfterCancel = await GetSlotAsync(shop, cancelSlot);
        Assert.Equal((byte)0x20, returnedAfterCancel!.Snapshot.Attribute);

        // List 0x20 capsule & buyout via BuyPiecesAsync (A21 0x014E path for 1-count stackables with null UnitPrice) -> buyer3 receives 0x00.
        var listBuyout = await RunTxAsync(shop, () => auction.ListAsync(new(1), new AuctionListingRequest(
            AuctionMarket.Items,
            new AuctionLotSource.CarriedItem(cancelSlot, NormalCapsule, 1),
            new AuctionPricing(null, 5000, null)), default));
        Assert.True(listBuyout.Succeeded);
        var bought = await RunTxAsync(shop, () => auction.BuyPiecesAsync(new(3), listBuyout.Receipt!.Listing, 1, 5000, default));
        Assert.True(bought.Succeeded);
        var buyoutMail = (await mailbox.InboxAsync(new(3))).OrderBy(m => m.Id).Last();
        var claimBuyout = await RunTxAsync(shop, () => shop.Host.Services.GetRequiredService<IMailboxDomainService>().ClaimAsync(new(3), Assert.Single(buyoutMail.Attachments).Id, default));
        var buyoutSlot = Assert.Single(claimBuyout.Changes, c => c.ItemId == NormalCapsule && c.Slot is not null).Slot!.Value;
        var boughtCap = await GetSlotAsync(shop, new CharacterId(3), buyoutSlot);
        Assert.NotNull(boughtCap);
        Assert.Equal((byte)0x00, boughtCap.Snapshot.Attribute);

        // --- F. Opening capsule 10002395 (both 0x00 and 0x20) restores creature egg 63143 ---
        var opener = shop.Host.Services.GetRequiredService<IPackageOpeningDomainService>();
        // Open spent 0x00 capsule on character 1 (slot 1).
        var openSpent = await RunTxAsync(shop, () =>
        {
            using var fp = new TestEffectFootprints.Lease(shop.Host.Session);
            return opener.OpenAsync(shop.Host.Session, new(new(BusinessInventorySpace.Consumable, 1), []), shop.Host.Clock.GetUtcNow(), fp, default);
        });
        Assert.Equal(OpeningRejection.None, openSpent.Rejection);
        Assert.Null(await GetSlotAsync(shop, new(BusinessInventorySpace.Consumable, 1)));

        // Also open a fresh 0x20 capsule on character 1 (slot 4).
        await SeedCapsuleAsync(shop, new CharacterId(1), 4, NormalCapsule, attribute: 0x20);
        var openFresh = await RunTxAsync(shop, () =>
        {
            using var fp = new TestEffectFootprints.Lease(shop.Host.Session);
            return opener.OpenAsync(shop.Host.Session, new(new(BusinessInventorySpace.Consumable, 4), []), shop.Host.Clock.GetUtcNow(), fp, default);
        });
        Assert.Equal(OpeningRejection.None, openFresh.Rejection);
        Assert.Null(await GetSlotAsync(shop, new(BusinessInventorySpace.Consumable, 4)));

        // Reload character 1 inventory & creatures: two 63143 eggs with valid CreatureDetail (level 1, stomach 100).
        var afterOpen = await shop.Host.Services.GetRequiredService<ICharacterInventoryEntryDomainService>()
            .LoadAsync(new(1), new(1), default);
        var pets = afterOpen.Containers.Single(c => c.ContainerType == InventoryContainerType.Pet).Items;
        Assert.Equal(2, pets.Count);
        Assert.All(pets, item => Assert.Equal(NormalEgg, item.Core.ItemId));
        var creatureStates = await RunTxAsync(shop, () => shop.Host.Services.GetRequiredService<ICreatureDomainService>()
            .GetStore(new(1)).ReadAllAsync(default));
        Assert.Equal(2, creatureStates.Count);
        Assert.All(creatureStates, pet =>
        {
            Assert.Equal((byte)1, pet.Level);
            Assert.Equal(100, pet.Stomach);
        });
    }

    [SkippableFact]
    public async Task Trade_settlement_updates_only_the_delivered_part_and_rolls_back_failed_placement()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = LimitedStackFixture();
        var buyer = AddBuyer(shop);
        var source = new BusinessSlot(BusinessInventorySpace.Consumable, 0);
        await SeedStackAsync(shop, shop.Host.Session.CharacterId, source, LimitedStack, 0x20, count: 3);
        var before = (await GetSlotAsync(shop, source))!.Snapshot;
        var assets = shop.Host.Services.GetRequiredService<PlayerTradeAssets>();
        var trade = new PlayerTradeSession(shop.Host.Session, buyer, 3, shop.Host.Clock.GetUtcNow().AddMinutes(1));
        var offer = await RunTxAsync(shop, () => assets.QuoteAsync(shop.Host.Session, new TradeSource(source, LimitedStack), 1, default));
        Assert.NotNull(offer);
        trade.Left.Offers.Add(1, offer);

        shop.Host.Sql("""
            CREATE TRIGGER reject_trade_item BEFORE INSERT ON item_slots
            WHEN NEW.owner_scope='character' AND NEW.owner_id=3
            BEGIN SELECT RAISE(ABORT,'forced trade placement failure'); END;
            """);
        await Assert.ThrowsAsync<SqliteException>(() => RunTxAsync(shop, () => assets.ExchangeAsync(trade, default)));
        Assert.Equal(before, (await GetSlotAsync(shop, source))!.Snapshot);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM item_slots WHERE owner_scope='character' AND owner_id=3"));
        shop.Host.Sql("DROP TRIGGER reject_trade_item");

        Assert.True(await RunTxAsync(shop, () => assets.ExchangeAsync(trade, default)));
        Assert.Equal(before with { Count = 2 }, (await GetSlotAsync(shop, source))!.Snapshot);
        var received = await GetSlotAsync(shop, buyer.CharacterId, new(BusinessInventorySpace.QuickSlot, 0))
            ?? await GetSlotAsync(shop, buyer.CharacterId, source);
        Assert.Equal(before with { Count = 1, Attribute = 0 }, received!.Snapshot);
    }

    [SkippableFact]
    public async Task Partial_auction_sale_spends_only_the_bought_part_and_cancel_preserves_the_rest()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = LimitedStackFixture();
        var buyer = AddBuyer(shop);
        var seller = shop.Host.Session.CharacterId;
        var source = new BusinessSlot(BusinessInventorySpace.Consumable, 0);
        await SeedStackAsync(shop, seller, source, LimitedStack, 0x20, count: 3);
        var auction = shop.Host.Services.GetRequiredService<IAuctionHouseDomainService>();
        var mailbox = shop.Host.Services.GetRequiredService<IMailboxDomainService>();
        var listed = await RunTxAsync(shop, () => auction.ListAsync(seller, new AuctionListingRequest(
            AuctionMarket.Items, new AuctionLotSource.CarriedItem(source, LimitedStack, 2),
            new AuctionPricing(null, 10000, 5000)), default));
        Assert.True(listed.Succeeded);
        var id = listed.Receipt!.Listing;
        Assert.Equal(1, (await GetSlotAsync(shop, source))!.Count);

        shop.Host.Sql("CREATE TRIGGER reject_auction_sale BEFORE INSERT ON auction_trades BEGIN SELECT RAISE(ABORT,'forced auction failure'); END;");
        await Assert.ThrowsAsync<SqliteException>(() => RunTxAsync(shop, () => auction.BuyPiecesAsync(buyer.CharacterId, id, 1, 5000, default)));
        Assert.Equal(2, shop.Host.Scalar("SELECT item_count FROM auction_custody"));
        Assert.Equal(500000, shop.Host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=3"));
        Assert.Empty(await TestUseCase.Mailbox(shop.Host.Services).InboxAsync(buyer.CharacterId));
        shop.Host.Sql("DROP TRIGGER reject_auction_sale");

        Assert.True((await RunTxAsync(shop, () => auction.BuyPiecesAsync(buyer.CharacterId, id, 1, 5000, default))).Succeeded);
        Assert.Equal(1, shop.Host.Scalar("SELECT item_count FROM auction_custody"));
        await RunTxAsync(shop, () => auction.CancelAsync(seller, AuctionMarket.Items, id, default));
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM auction_custody"));
        Assert.Equal((byte)0x20, (await GetSlotAsync(shop, source))!.Snapshot.Attribute);

        foreach (var (recipient, expected) in new (CharacterId, byte)[] { (buyer.CharacterId, 0), (seller, 0x20) })
        {
            var inbox = await TestUseCase.Mailbox(shop.Host.Services).InboxAsync(recipient);
            var attachment = Assert.Single(inbox.SelectMany(message => message.Attachments),
                item => item.Asset is MailAsset.Stackable { ItemId: LimitedStack, Count: 1 });
            var receipt = await RunTxAsync(shop, () => mailbox.ClaimAsync(recipient, attachment.Id, default));
            var slot = Assert.Single(receipt.Changes, item => item.ItemId == LimitedStack).Slot!.Value;
            Assert.Equal(expected, (await GetSlotAsync(shop, recipient, slot))!.Snapshot.Attribute);
        }
    }

    [SkippableFact]
    public async Task PrivateStore_partial_buy_spends_only_the_sold_part_and_full_bag_rolls_back()
    {
        Skip.If(new PvfContentOptions().ResolveArchivePath() is null, "PVF_ARCHIVE_PATH is not available.");
        using var shop = LimitedStackFixture();
        var buyerSession = AddBuyer(shop);
        shop.Host.Sql($"INSERT INTO account_premiums(account_id,premium_type,end_time) VALUES(1,{(int)Dfo.Server.Abstractions.Accounts.PremiumServiceType.PrivateStoreLicense},2147400000)");

        TestGameplay.Run(shop.Host.Services, () =>
            shop.Host.Services.GetRequiredService<IOnlineCharacterRuntimeDomainService>().Begin(
                shop.Host.Session, new TownAreaKey(1, 11, 1, 1), new(11, 1, 100, 100, 0), true, 100));

        var source = new BusinessSlot(BusinessInventorySpace.Consumable, 0);
        await SeedStackAsync(shop, new(1), source, LimitedStack, attribute: 0x20, count: 3);

        var stores = shop.Host.Services.GetRequiredService<IPrivateStoreDomainService>();
        var spot = new PrivateStoreSpot(1, 11, 1, 100, 100);
        await RunTxAsync(shop, () => stores.OpenAsync(shop.Host.Session, spot, null, default));
        await RunTxAsync(shop, () => stores.DisplayAsync(shop.Host.Session, "cap"u8.ToArray(),
        [
            new(0, 5000, new(BusinessInventorySpace.Consumable, 0), 2),
        ], default));

        // Visitor inspects displayed stall inside a read-only transaction (matches GamePrivateStoreCommand.EnterAsync).
        var viewed = await TestGameplay.RunAsync(shop.Host.Services, async () =>
        {
            await using var readOnlyTx = shop.Host.Services.GetRequiredService<DomainTransactionScope>().Begin(readOnly: true);
            var goods = await stores.ReadGoodsAsync(new(1), default);
            await readOnlyTx.CommitAsync(default);
            return goods;
        });
        var line = Assert.Single(viewed);
        Assert.Equal(2, line.Snapshot.Count);
        Assert.Equal((byte)0x20, line.Snapshot.Attribute);
        Assert.Equal(1, (await GetSlotAsync(shop, source))!.Count);

        // Buyer purchases slot 0 -> receives capsule with Attribute == 0x00.
        var purchase = await RunTxAsync(shop, () => stores.BuyAsync(buyerSession, new(1), 0, 1, default));
        Assert.Equal(1, purchase.RemainingCount);
        Assert.Equal((byte)0x00, purchase.Bought.Attribute);
        var buyerCapSlot = Assert.Single(purchase.BuyerChanges, c => c.ItemId == LimitedStack && c.Slot is not null).Slot!.Value;
        var buyerCap = await GetSlotAsync(shop, new CharacterId(3), buyerCapSlot);
        Assert.NotNull(buyerCap);
        Assert.Equal((byte)0x00, buyerCap.Snapshot.Attribute);

        var buyerBag = shop.Host.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
            .GetPersistentStore(new(InventoryOwnerType.Character, buyerSession.CharacterId.Value), BusinessInventoryStoreKind.Item);
        foreach (var space in new[] { BusinessInventorySpace.Consumable, BusinessInventorySpace.QuickSlot })
        {
            var openSlots = await RunTxAsync(shop, () => buyerBag.GetContainer(space).OpenSlotCountAsync(default));
            for (var index = 0; index < openSlots; index++)
            {
                var slot = new BusinessSlot(space, index);
                if (slot != buyerCapSlot)
                    await SeedStackAsync(shop, buyerSession.CharacterId, slot, LimitedStack, attribute: 0x20);
            }
        }
        // Prevent another delivery from merging with the first purchase.
        await RunTxAsync(shop, async () =>
        {
            var container = buyerBag.GetContainer(buyerCapSlot.Space);
            var item = await container.GetAsync(buyerCapSlot.Index, default);
            await container.UpdateAsync(item!, snapshot => snapshot with { Attribute = 1 }, default);
            return true;
        });
        var buyerGold = shop.Host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=3");
        var sellerGold = shop.Host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=1");
        var full = await Assert.ThrowsAsync<PrivateStoreRefusedException>(() =>
            RunTxAsync(shop, () => stores.BuyAsync(buyerSession, new(1), 0, 1, default)));
        Assert.Equal(PrivateStoreRefusal.NoRoom, full.Refusal);
        Assert.Equal(buyerGold, shop.Host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=3"));
        Assert.Equal(sellerGold, shop.Host.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=1"));
        var unsold = Assert.Single(await RunTxAsync(shop, () => stores.ReadGoodsAsync(new(1), default)));
        Assert.Equal(line.Snapshot with { Count = 1 }, unsold.Snapshot);

        var closed = await RunTxAsync(shop, () => stores.CloseAsync(shop.Host.Session, default));
        Assert.NotNull(closed);
        var sellerCapSlot = Assert.Single(closed.Changes, c => c.ItemId == LimitedStack && c.Slot is not null).Slot!.Value;
        var sellerCap = await GetSlotAsync(shop, new CharacterId(1), sellerCapSlot);
        Assert.NotNull(sellerCap);
        Assert.Equal((byte)0x20, sellerCap.Snapshot.Attribute);
        Assert.Equal(0, shop.Host.Scalar("SELECT COUNT(*) FROM private_store_custody"));
    }

    private static CeraShopFixture LimitedStackFixture() =>
        new(useArchive: true, configure: services =>
        {
            services.AddSingleton<PvfMailItemDefinitionSource>();
            services.AddSingleton<IMailItemDefinitionSource, LimitedStackMailDefinitions>();
        });

    // Native creature capsules have a stack limit of one. Use a stackable consumable
    // with a test-only transfer limit to exercise true partial transfers.
    private sealed class LimitedStackMailDefinitions(PvfMailItemDefinitionSource archive) : IMailItemDefinitionSource
    {
        public ValueTask<MailItemDefinition?> GetAsync(int itemId, CancellationToken ct) => itemId == LimitedStack
            ? ValueTask.FromResult<MailItemDefinition?>(new(MailItemAttachType.TradeLimit, "test declaration", 1))
            : archive.GetAsync(itemId, ct);
    }

    private static SelectedSessionIdentity AddBuyer(CeraShopFixture shop)
    {
        shop.Host.Sql("""
            INSERT INTO accounts(account_id,m_id,cera) VALUES(2,'buyer',100000);
            INSERT INTO characters(character_id,account_id,name,job,level,slot_index) VALUES(3,2,'buyer3',12,85,0);
            INSERT INTO character_stats(character_id,carried_gold) VALUES(3,500000);
            """);
        RegisterContainers(shop, new(2), new(3), includeCargo: false);
        var registry = shop.Host.Services.GetRequiredService<OnlineStateRegistry>();
        return TestGameplay.Run(shop.Host.Services, () =>
        {
            var conn = new NetworkConnectionContext(new("buyer-conn"), NetworkEndpointKind.Game, 10011);
            var online = registry.RegisterConnection(conn).OnlineUserId;
            registry.Authenticate(online, new(2));
            var buyer = SelectedSessionIdentity.Create(new(2), new(3), conn.ConnectionId,
                registry.GetRequiredUser(online).Generation, 10011);
            registry.Select(buyer);
            registry.EnterWorld(buyer);
            return buyer;
        });
    }

    private static Task<CreatureSealOutcome> SealAsync(
        CeraShopFixture shop, BusinessSlot toolSlot, BusinessSlot creatureSlot, int expectedCreatureId) =>
        RunTxAsync(shop, () => shop.Host.Services.GetRequiredService<ICreatureSealDomainService>()
            .SealAsync(shop.Host.Session, toolSlot, creatureSlot, expectedCreatureId, default));

    private static async Task<ItemReference?> GetSlotAsync(CeraShopFixture shop, BusinessSlot slot) =>
        await GetSlotAsync(shop, shop.Host.Session.CharacterId, slot);

    private static Task<ItemReference?> GetSlotAsync(CeraShopFixture shop, CharacterId characterId, BusinessSlot slot) =>
        RunTxAsync(shop, async () =>
        {
            var container = shop.Host.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetPersistentStore(new ContainerOwner(InventoryOwnerType.Character, characterId.Value), BusinessInventoryOwnership.StoreOf(slot.Space))
                .FindContainer(slot.Space);
            return container is null ? null : await container.GetAsync(slot.Index, default);
        });

    private static Task ClearSlotAsync(CeraShopFixture shop, BusinessSlot slot) =>
        RunTxAsync(shop, async () =>
        {
            var container = shop.Host.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetStore(shop.Host.Session.CharacterId, BusinessInventoryOwnership.StoreOf(slot.Space))
                .GetContainer(slot.Space);
            var existing = await container.GetAsync(slot.Index, default);
            if (existing is not null)
            {
                var taken = await container.TakeAsync(existing, null, default);
                await shop.Host.Services.GetRequiredService<IItemLifecycleDomainService>().DeleteItemAsync(taken, default);
            }
            return true;
        });

    private static Task SeedToolAsync(CeraShopFixture shop, int slotIndex, int itemId, int count, byte lockId = 0, int expireTime = 0) =>
        RunTxAsync(shop, async () =>
        {
            var lifecycle = shop.Host.Services.GetRequiredService<IItemLifecycleDomainService>();
            var container = shop.Host.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetStore(shop.Host.Session.CharacterId, BusinessInventoryStoreKind.Item)
                .GetContainer(BusinessInventorySpace.Consumable);
            var record = await lifecycle.CreateAsync(new ItemSnapshot
            {
                ItemId = itemId,
                Count = count,
                IsPile = true,
                Type = ItemTraits.Consumable,
                LegacyKind = 2,
                EquipmentLockId = lockId,
                ExpireTime = expireTime,
                Marker16 = -1,
                RandomOptionChangedIndex = byte.MaxValue,
            }, default);
            await container.PutAsync(slotIndex, record, default);
            return true;
        });

    private static Task SeedCapsuleAsync(CeraShopFixture shop, CharacterId characterId, int slotIndex, int capsuleId, byte attribute) =>
        SeedStackAsync(shop, characterId, new(BusinessInventorySpace.Consumable, slotIndex), capsuleId, attribute);

    private static Task SeedStackAsync(CeraShopFixture shop, CharacterId characterId, BusinessSlot slot, int itemId, byte attribute, int count = 1) =>
        RunTxAsync(shop, async () =>
        {
            var lifecycle = shop.Host.Services.GetRequiredService<IItemLifecycleDomainService>();
            var container = shop.Host.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetPersistentStore(new(InventoryOwnerType.Character, characterId.Value), BusinessInventoryStoreKind.Item)
                .GetContainer(slot.Space);
            var record = await lifecycle.CreateAsync(new ItemSnapshot
            {
                ItemId = itemId,
                Count = count,
                IsPile = true,
                Type = ItemTraits.Consumable,
                LegacyKind = 2,
                Attribute = attribute,
                Marker16 = -1,
                RandomOptionChangedIndex = byte.MaxValue,
            }, default);
            await container.PutAsync(slot.Index, record, default);
            return true;
        });

    private static Task SeedCreatureAsync(CeraShopFixture shop, BusinessInventorySpace space, int slotIndex, int creatureItemId, byte lockId = 0, int expireTime = 0) =>
        RunTxAsync(shop, async () =>
        {
            var lifecycle = shop.Host.Services.GetRequiredService<IItemLifecycleDomainService>();
            var store = shop.Host.Services.GetRequiredService<ICharacterBusinessInventoryDomainService>()
                .GetStore(shop.Host.Session.CharacterId, BusinessInventoryOwnership.StoreOf(space));
            var container = store.GetContainer(space);
            var record = await lifecycle.CreateAsync(new ItemSnapshot
            {
                ItemId = creatureItemId,
                Count = 1,
                IsPile = false,
                Type = ItemTraits.Creature,
                LegacyKind = 5,
                EquipmentLockId = lockId,
                ExpireTime = expireTime,
                Marker16 = -1,
                RandomOptionChangedIndex = byte.MaxValue,
                CreatureDetail = new(100, 0, 0, 0, 0, 1, [], 0),
            }, default);
            await container.PutAsync(slotIndex, record, default);
            return true;
        });

    private static void RegisterContainers(CeraShopFixture shop, AccountId accountId, CharacterId characterId, bool includeCargo)
    {
        TestGameplay.Run(shop.Host.Services, () =>
        {
            var registry = shop.Host.Services.GetRequiredService<ICharacterContainerDomainService>();
            var items = shop.Host.Services.GetRequiredService<IItemDomainStore>();
            var tx = shop.Host.Services.GetRequiredService<IDomainTransactionAccessor>();
            var placements = shop.Host.Services.GetRequiredService<IItemPlacementRuleService>();
            var slotRules = shop.Host.Services.GetRequiredService<IItemSlotRuleService>();
            foreach (var type in (InventoryContainerType[])[InventoryContainerType.Main, InventoryContainerType.Equipment, InventoryContainerType.Pet, InventoryContainerType.PersonalCargo])
            {
                if (registry.FindContainer(characterId, type) is null)
                    registry.Register(characterId, new PersistentItemContainer(
                        ContainerId.ForCharacter(characterId, type), new(type, 0), items, tx, placements, slotRules));
            }
            if (includeCargo && registry.FindContainer(characterId, InventoryContainerType.AccountCargo) is null)
            {
                registry.Register(characterId, new PersistentItemContainer(
                    ContainerId.ForAccount(accountId, InventoryContainerType.AccountCargo),
                    new(InventoryContainerType.AccountCargo, 0), items, tx, placements, slotRules));
            }
        });
    }

    private static Task<T> RunTxAsync<T>(CeraShopFixture shop, Func<ValueTask<T>> action) =>
        TestGameplay.RunAsync(shop.Host.Services, async () =>
        {
            await using var tx = shop.Host.Services.GetRequiredService<DomainTransactionScope>().Begin();
            try
            {
                var result = await action();
                await tx.CommitAsync(default);
                return result;
            }
            catch (Exception cause)
            {
                await tx.AbortAsync(cause);
                throw;
            }
        });
}
