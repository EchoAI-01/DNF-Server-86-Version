using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.Transactions;
using Dfo.Server.Application.Auction;
using Dfo.Server.Application.Tests.Inventory;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Auction;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Infrastructure.Content;
using Dfo.Server.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Dfo.Server.Application.Tests.Auction;

/// <summary>
/// Real-PVF proof that the house catalog is built from this archive and its listings can be bought.
/// </summary>
public sealed class AuctionRestockRealPvfTests
{
    [SkippableFact]
    public async Task Real_pvf_restock_catalog_is_large_and_house_equipment_stackable_and_gold_can_be_bought()
    {
        Skip.If(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PVF_ARCHIVE_PATH")),
            "PVF_ARCHIVE_PATH is not available.");
        using var shop = new ShopFixture(services =>
            services.AddSingleton<IItemPlacementDefinitionSource, PvfItemPlacementDefinitionSource>(), useArchive: true);
        shop.Sql("""
            UPDATE character_stats SET carried_gold=1000000000 WHERE character_id=1;
            UPDATE accounts SET cera=1000000 WHERE account_id=1;
            """);
        var rules = shop.Services.GetRequiredService<IAuctionRestockRuleService>();
        var now = shop.Clock.GetUtcNow();

        var plan = await rules.PlanAsync(now, AuctionRestockConfiguration.Default with { Enabled = true }, false,
            new Dictionary<int, int>(), new Dictionary<int, int>(), new Dictionary<int, int>(), default);

        Assert.True(plan.Listings.Count > 30000, $"real PVF restock produced only {plan.Listings.Count} rows");
        var equipmentDrafts = plan.Listings.Where(x => x.Market == AuctionMarket.Items && x.Category == AuctionRestockItemCategory.Equipment).ToArray();
        var stackableDrafts = plan.Listings.Where(x => x.Market == AuctionMarket.Items && x.Category is AuctionRestockItemCategory.Material or AuctionRestockItemCategory.Consumable).ToArray();
        var goldDrafts = plan.Listings.Where(x => x.Market == AuctionMarket.GoldConsignment).ToArray();
        Assert.True(equipmentDrafts.Length > 20000);
        Assert.True(stackableDrafts.Length > 5000);
        Assert.Equal(1700, goldDrafts.Length);
        Assert.All(equipmentDrafts, draft => Assert.False(draft.Item!.IsPile));
        Assert.All(stackableDrafts, draft => Assert.True(draft.Item!.IsPile));
        Assert.All(goldDrafts, draft => Assert.Null(draft.Item));

        var equipment = equipmentDrafts.OrderBy(x => x.Pricing.BuyoutPrice).First();
        var stackable = stackableDrafts.OrderBy(x => x.Pricing.BuyoutPrice).First();
        var gold = goldDrafts.OrderBy(x => x.Pricing.BuyoutPrice).First();
        var inserted = new Dictionary<string, AuctionListingId>();
        await InTransactionAsync(shop, async (items, store) =>
        {
            foreach (var (name, draft) in new[] { ("equipment", equipment), ("stackable", stackable), ("gold", gold) })
                inserted[name] = await store.InsertAsync(ToListing(draft), default);
            var item = stackable.Item ?? throw new InvalidDataException("The stackable draft has no snapshot.");
            await ((IAuctionItemCustodySession)items).AcceptAuctionLotAsync(inserted["stackable"],
                await items.CreateAsync(item, default), default);
        });
        Assert.Equal(1, shop.Scalar($"SELECT COUNT(*) FROM auction_custody WHERE listing_id={inserted["stackable"].Value}"));
        Assert.Equal(0, shop.Scalar($"SELECT COUNT(*) FROM auction_custody WHERE listing_id={inserted["equipment"].Value}"));

        await BuyAsync(shop, equipment);
        await BuyAsync(shop, stackable);
        await BuyAsync(shop, gold);

        Assert.Equal(0, shop.Scalar($"SELECT COUNT(*) FROM auction_listings WHERE listing_id IN ({inserted["equipment"].Value},{inserted["stackable"].Value},{inserted["gold"].Value}) AND state<>1"));
        Assert.Equal(0, shop.Scalar($"SELECT COUNT(*) FROM mailbox_messages WHERE receiver_character_id BETWEEN {AuctionBotSellers.FirstCharacterId} AND {AuctionBotSellers.LastCharacterId}"));
        Assert.Equal(1, shop.Scalar($"SELECT COUNT(*) FROM mailbox_attachments WHERE item_template_id={equipment.ItemId} AND asset_kind='equipment'"));
        Assert.Equal(1, shop.Scalar($"SELECT COUNT(*) FROM mailbox_attachments WHERE item_template_id={stackable.ItemId} AND asset_kind='stackable'"));
        Assert.Equal(1, shop.Scalar($"SELECT COUNT(*) FROM items i JOIN mailbox_attachments a ON a.source_item_uid=i.item_uid WHERE a.item_template_id={equipment.ItemId} AND a.asset_kind='equipment'"));
        Assert.Equal(gold.GoldAmount, shop.Scalar($"SELECT gold_amount FROM mailbox_attachments WHERE asset_kind='gold' AND message_id IN (SELECT message_id FROM mailbox_messages WHERE receiver_character_id=1)"));
        Assert.Equal(1_000_000 - gold.Pricing.BuyoutPrice!.Value, shop.Scalar("SELECT cera FROM accounts WHERE account_id=1"));
        Assert.Equal(1_000_000_000 - equipment.Pricing.BuyoutPrice!.Value - stackable.Pricing.BuyoutPrice!.Value,
            shop.Scalar("SELECT carried_gold FROM character_stats WHERE character_id=1"));
    }

    private static async Task InTransactionAsync(ShopFixture shop,
        Func<IItemDomainStoreSession, IAuctionDomainStore, Task> body)
    {
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var scope = shop.Services.GetRequiredService<DomainTransactionScope>();
            await using var tx = scope.Begin();
            await body(shop.Services.GetRequiredService<IItemDomainStore>().SessionIn(scope.Current!),
                shop.Services.GetRequiredService<IAuctionDomainStore>());
            await tx.CommitAsync(default);
        });
    }

    private static async Task BuyAsync(ShopFixture shop, AuctionRestockDraft draft)
    {
        await TestGameplay.RunAsync(shop.Services, async () =>
        {
            var scope = shop.Services.GetRequiredService<DomainTransactionScope>();
            await using var tx = scope.Begin();
            var house = shop.Services.GetRequiredService<IAuctionHouseDomainService>();
            var listing = await shop.Services.GetRequiredService<IAuctionQueryDomainService>()
                .BySellerAsync(draft.Seller, draft.Market, 10, default);
            var target = listing.Single(x => x.ItemId == draft.ItemId);
            _ = await house.BidAsync(new CharacterId(1), draft.Market, target.Id, draft.Pricing.BuyoutPrice!.Value, default);
            await tx.CommitAsync(default);
        });
    }

    private static AuctionListing ToListing(AuctionRestockDraft draft) =>
        new(default, draft.Market, AuctionListingState.Active, draft.Seller, draft.SellerAccount, draft.SellerName,
            draft.ItemId, draft.Quantity, draft.Quantity, draft.GoldAmount, draft.Pricing, null, null, null,
            draft.Deposit, draft.FeeRateBasisPoints, draft.CreatedAt, draft.ExpiresAt, draft.Item);
}
