using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Accounts;
using Dfo.Server.Application.Auction;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Mail;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Persistence.Accounts;
using Dfo.Server.Persistence.Auction;
using Dfo.Server.Persistence.Characters;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Inventory;
using Dfo.Server.Persistence.Mail;
using Dfo.Server.Testing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Dfo.Server.Persistence.Tests.Auction;

public sealed partial class AuctionCustodyAndStoreTests
{
    private static readonly CharacterId BotSeller = new(AuctionBotSellers.FirstCharacterId);
    private static readonly byte[] BotName = [0xE7, 0x96, 0xBE, 0xE9, 0xA3, 0x8E, 0xE5, 0x89, 0x91, 0xE5, 0xAE, 0xA2];

    private static AuctionListing HouseListing(AuctionMarket market, int itemId, int quantity, int goldAmount,
        AuctionPricing pricing, ItemSnapshot? snapshot, DateTimeOffset? expires = null) =>
        new(default, market, AuctionListingState.Active, BotSeller, new AccountId(0), BotName, itemId,
            quantity, quantity, goldAmount, pricing, null, null, null, 0, 500, At, expires ?? At.AddHours(48), snapshot);

    [Fact]
    public async Task House_equipment_listing_buys_into_buyer_mail_without_seller_payout_or_custody()
    {
        var house = RestockHouse();
        Execute("INSERT INTO character_stats(character_id,carried_gold) VALUES(72,100000)");
        AuctionListingId id = default;
        await InTransaction(async (_, store) => id = await store.InsertAsync(HouseListing(
            AuctionMarket.Items, 123, 1, 0, new(null, 5000), Sword() with { SealFlag = 1, InstanceValue = 999999998 }), default));

        await InTransaction(async (_, _) => await house.BidAsync(new(72), AuctionMarket.Items, id, 5000, default));

        Assert.Equal(95_000, Scalar("SELECT carried_gold FROM character_stats WHERE character_id=72"));
        Assert.Equal(1, Scalar("SELECT state FROM auction_listings WHERE listing_id=" + id.Value));
        Assert.Equal(1, Scalar("SELECT quantity_at_close FROM auction_listings WHERE listing_id=" + id.Value));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM auction_custody"));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM mailbox_messages WHERE receiver_character_id=72 AND sender_character_id=0 AND sender_name=''"));
        Assert.Equal(0, Scalar($"SELECT COUNT(*) FROM mailbox_messages WHERE receiver_character_id={BotSeller.Value}"));
        Assert.Equal(1, Mailed(72, "item_count", "equipment"));
        Assert.Equal(123, Scalar("SELECT item_template_id FROM mailbox_attachments WHERE asset_kind='equipment'"));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM items WHERE item_core IS NOT NULL"));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM auction_trades WHERE seller_character_id=" + BotSeller.Value + " AND buyer_character_id=72 AND price=5000"));
    }

    [Fact]
    public async Task House_stackable_listing_keeps_custody_and_can_be_bought_in_pieces()
    {
        var house = RestockHouse();
        Execute("INSERT INTO character_stats(character_id,carried_gold) VALUES(72,100000)");
        AuctionListingId id = default;
        await InTransaction(async (items, store) =>
        {
            id = await store.InsertAsync(HouseListing(
                AuctionMarket.Items, 3037, 30, 0, new(null, 3000, 100), Stones(30)), default);
            await ((IAuctionItemCustodySession)items).AcceptAuctionLotAsync(id,
                await items.CreateAsync(Stones(30), default), default);
        });

        Assert.Equal(30, Scalar("SELECT item_count FROM auction_custody WHERE kind='stackable'"));
        await InTransaction(async (_, _) => await house.BuyPiecesAsync(new(72), id, 12, 1200, default));
        Assert.Equal(18, Scalar("SELECT item_count FROM auction_custody WHERE kind='stackable'"));
        Assert.Equal(0, Scalar("SELECT state FROM auction_listings"));
        Assert.Equal(12, Mailed(72, "item_count", "stackable"));
        Assert.Equal(60, Scalar("SELECT SUM(fee) FROM auction_trades"));
        Assert.Equal(0, Scalar($"SELECT COUNT(*) FROM mailbox_messages WHERE receiver_character_id={BotSeller.Value}"));

        await InTransaction(async (_, _) => await house.BuyPiecesAsync(new(72), id, 18, 1800, default));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM auction_custody"));
        Assert.Equal(1, Scalar("SELECT state FROM auction_listings"));
        Assert.Equal(18, Scalar("SELECT quantity_at_close FROM auction_listings"));
        Assert.Equal(30, Mailed(72, "item_count", "stackable"));
        Assert.Equal(97_000, Scalar("SELECT carried_gold FROM character_stats WHERE character_id=72"));
        Assert.Equal(0, Scalar($"SELECT COUNT(*) FROM mailbox_messages WHERE receiver_character_id={BotSeller.Value}"));
    }

    [Fact]
    public async Task House_gold_consignment_pays_buyer_gold_and_skips_the_bot_seller_voucher()
    {
        var house = RestockHouse();
        Execute("UPDATE accounts SET cera=1000 WHERE account_id=2");
        AuctionListingId id = default;
        await InTransaction(async (_, store) => id = await store.InsertAsync(HouseListing(
            AuctionMarket.GoldConsignment, 2681725, 1, 1_000_000, new(null, 100), null), default));

        await InTransaction(async (_, _) => await house.BidAsync(new(72), AuctionMarket.GoldConsignment, id, 100, default));

        Assert.Equal(900, Scalar("SELECT cera FROM accounts WHERE account_id=2"));
        Assert.Equal(1_000_000, Mailed(72, "gold_amount", "gold"));
        Assert.Equal(0, Mailed(BotSeller.Value, "gold_amount", "token_cera"));
        Assert.Equal(1, Scalar("SELECT state FROM auction_listings"));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM auction_trades WHERE market=1 AND seller_character_id=" + BotSeller.Value));
    }

    [Fact]
    public async Task Bot_rows_are_excluded_from_player_expiry_and_cleanup_only_deletes_old_bot_rows()
    {
        AuctionListingId bot = default;
        await InTransaction(async (_, store) =>
        {
            bot = await store.InsertAsync(HouseListing(AuctionMarket.Items, 123, 1, 0, new(null, 5000),
                Sword() with { SealFlag = 1 }, At.AddHours(48)), default);
            Assert.Empty(await store.DueAsync(At.AddHours(49), 10, default));
            var active = await store.CountActiveByItemAsync(AuctionMarket.Items, At.AddHours(1), default);
            Assert.Equal(1, active[123]);
            var sellers = await store.CountActiveByBotSellerAsync(At.AddHours(1), default);
            Assert.Equal(1, sellers[BotSeller.Value]);
        });
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM auction_listings WHERE listing_id=" + bot.Value));
        await InTransaction(async (_, store) =>
            Assert.Empty(await store.ExpiredBotListingsAsync(At.AddHours(25), default)));
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM auction_listings WHERE listing_id=" + bot.Value));
        await InTransaction(async (items, store) =>
            Assert.Equal(1, await RemoveExpiredAsync(items, store, At.AddHours(73))));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM auction_listings WHERE listing_id=" + bot.Value));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM auction_custody"));
    }

    [Fact]
    public async Task House_stackable_bot_row_has_custody_and_deletes_it_on_cleanup()
    {
        AuctionListingId id = default;
        await InTransaction(async (items, store) =>
        {
            id = await store.InsertAsync(HouseListing(AuctionMarket.Items, 3037, 30, 0, new(null, 3000, 100),
                Stones(30), At.AddHours(48)), default);
            await ((IAuctionItemCustodySession)items).AcceptAuctionLotAsync(id,
                await items.CreateAsync(Stones(30), default), default);
            Assert.Equal(30, (await store.FindAsync(id, default))!.QuantityRemaining);
        });
        Assert.Equal(1, Scalar("SELECT COUNT(*) FROM auction_custody WHERE listing_id=" + id.Value));
        await InTransaction(async (items, store) =>
            Assert.Equal(1, await RemoveExpiredAsync(items, store, At.AddHours(73))));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM auction_custody"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM auction_listings WHERE listing_id=" + id.Value));
    }

    [Fact]
    public async Task Restocked_stackable_stock_is_created_and_destroyed_through_item_custody()
    {
        var lifecycle = new ItemLifecycleDomainService(Items(), scope, new RestockPlacements(),
            TestRequired.NoExpiration, new SettlementClock());
        var stock = new AuctionHouseStockDomainService(Items(), lifecycle, scope);
        AuctionListingId id = default;
        await InTransaction(async (_, store) =>
        {
            id = Assert.Single(await store.InsertRestockAsync(
                [HouseListing(AuctionMarket.Items, 3037, 30, 0, new(null, 3000, 100), Stones(30))], default));
            await stock.StockAsync(id, Stones(30), default);
            Assert.Equal(30, (await store.FindAsync(id, default))!.QuantityRemaining);
            Assert.Equal(0, Scalar("SELECT COUNT(*) FROM items"));
        });
        Assert.Equal(30, Scalar("SELECT item_count FROM auction_custody WHERE listing_id=" + id.Value));

        await InTransaction(async (_, store) =>
        {
            var listing = Assert.Single(await store.ExpiredBotListingsAsync(At.AddHours(73), default));
            await stock.DestroyAsync(listing, default);
            Assert.Equal(1, await store.DeleteBotListingsAsync([listing.Id], default));
        });
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM auction_custody WHERE listing_id=" + id.Value));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM auction_listings WHERE listing_id=" + id.Value));
    }

    private static async ValueTask<int> RemoveExpiredAsync(IItemDomainStoreSession items, SqliteAuctionDomainStore store,
        DateTimeOffset before)
    {
        var expired = await store.ExpiredBotListingsAsync(before, default);
        foreach (var listing in expired)
            if (listing.Item is { IsPile: true })
                await items.DeleteItemAsync(
                    await ((IAuctionItemCustodySession)items).TakeAuctionLotAsync(listing.Id, null, default), default);
        return await store.DeleteBotListingsAsync(expired.Select(listing => listing.Id).ToArray(), default);
    }

    private AuctionHouseDomainService RestockHouse()
    {
        var database = new SqliteDatabase(path, scope);
        var owners = new SqliteCharacterTable(database, TimeProvider.System);
        var events = new DiscardingEventService();
        var clock = new SettlementClock();
        var store = Items();
        var placements = new RestockPlacements();
        var lifecycle = new ItemLifecycleDomainService(store, scope, placements, TestRequired.NoExpiration, clock);
        var characters = new CharacterDomainService(new SqliteCharacterCarriedGoldTable(database),
            TestRequired.Absent<ICarriedGoldRuleService>(), owners, TestRequired.Absent<ICharacterSkillPointDomainService>(),
            TestRequired.Absent<ICharacterStatRuleService>(), TestRequired.Absent<ICharacterSkillStateDomainService>(),
            TestRequired.Absent<IExperienceRuleService>(), TestRequired.Absent<IExperienceCapsuleDomainService>(),
            TestRequired.InitialHonor, scope, events);
        var wallets = new AccountWalletDomainService(new SqliteAccountTable(database), new AccountWalletRuleService(), scope);
        var sendRules = TestRequired.Absent<IMailItemRuleService>();
        var inventories = TestRequired.Absent<ICharacterBusinessInventoryDomainService>();
        var transfers = new MailItemTransfers(placements, inventories, TestRequired.Absent<IItemArrivalRuleService>(),
            lifecycle, sendRules, owners);
        var mailbox = new MailboxDomainService(new SqliteMailboxRepository(database, store, scope), characters,
            owners, transfers, scope, clock, events, wallets);
        var rules = new AuctionRuleService(TestRequired.Absent<IAuctionItemDefinitionSource>(), sendRules,
            new GoldLimitRuleService(), new ConfigurationBuilder().Build());
        return new AuctionHouseDomainService(Listings(), rules,
            new AuctionLotHandling(rules, sendRules, inventories, characters, lifecycle, store, scope, mailbox),
            new AuctionPurse(characters, wallets, mailbox), characters, owners, new SqliteCharacterGoldLimitTable(database),
            TestRequired.Absent<IPremiumServiceDomainService>(), scope, clock);
    }

    private sealed class RestockPlacements : IItemPlacementRuleService
    {
        public ValueTask<ItemPlacement?> PlacementForAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(itemId switch
            {
                123 => new ItemPlacement(1, 1, new(BusinessInventorySpace.CarriedEquipment, 0, 55))
                {
                    WorldClass = ItemWorldClass.Equipment, ItemId = itemId,
                },
                3037 => new ItemPlacement(2, 1000, new(BusinessInventorySpace.Consumable, 0, 55))
                {
                    WorldClass = ItemWorldClass.Interchangeable, ItemId = itemId,
                },
                _ => (ItemPlacement?)null,
            });

        public ValueTask<BusinessSlot?> WornSlotForAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult<BusinessSlot?>(null);

        public ValueTask<ItemWorldClass> ClassifyAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(itemId == 123 ? ItemWorldClass.Equipment : ItemWorldClass.Interchangeable);

        public ValueTask<bool> IsEquipmentAsync(int itemId, CancellationToken cancellationToken) =>
            ValueTask.FromResult(itemId == 123);
    }
}
