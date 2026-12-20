using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Auction;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Auction;

internal interface IAuctionRestockDomainService
{
    /// <summary><paramref name="manual"/> keeps a GM-triggered restock working while automatic refill is off.</summary>
    ValueTask<AuctionRestockResult> RestockAsync(bool manual, CancellationToken cancellationToken);
}

internal sealed class AuctionRestockDomainService(
    IAuctionRestockRuleService rules,
    AuctionRestockConfigurationDomainService configuration,
    IAuctionDomainStore store,
    AuctionHouseStockDomainService stock,
    IDomainTransactionAccessor transactions,
    TimeProvider clock,
    ILogger<AuctionRestockDomainService> logger) : IAuctionRestockDomainService
{
    public async ValueTask<AuctionRestockResult> RestockAsync(bool manual, CancellationToken cancellationToken)
    {
        if (transactions.Current is not { IsReadOnly: false })
            throw new InvalidOperationException("Auction restock requires a writable transaction.");
        var snapshot = await configuration.ReadEffectiveAsync(cancellationToken).ConfigureAwait(false);
        var settings = snapshot.Configuration;
        if (!manual && !settings.Enabled) return new(0, 0, 0, 0, 0, 0);
        var now = clock.GetUtcNow();
        var activeItems = await store.CountActiveByItemAsync(AuctionMarket.Items, now, cancellationToken).ConfigureAwait(false);
        var activeGold = await store.CountActiveByItemAsync(AuctionMarket.GoldConsignment, now, cancellationToken).ConfigureAwait(false);
        var occupancy = await store.CountActiveByBotSellerAsync(now, cancellationToken).ConfigureAwait(false);
        var plan = await rules.PlanAsync(now, settings, manual, activeItems, activeGold, occupancy, cancellationToken).ConfigureAwait(false);
        var expired = await store.ExpiredBotListingsAsync(plan.ExpiredCutoff, cancellationToken).ConfigureAwait(false);
        foreach (var listing in expired)
            await stock.DestroyAsync(listing, cancellationToken).ConfigureAwait(false);
        var removed = await store.DeleteBotListingsAsync(expired.Select(listing => listing.Id).ToArray(), cancellationToken)
            .ConfigureAwait(false);
        var equipment = 0;
        var material = 0;
        var consumable = 0;
        var gold = 0;
        if (plan.Listings.Count > 0)
        {
            var listings = new AuctionListing[plan.Listings.Count];
            for (var index = 0; index < plan.Listings.Count; index++)
            {
                var draft = plan.Listings[index];
                listings[index] = new(default, draft.Market, AuctionListingState.Active, draft.Seller,
                    draft.SellerAccount, draft.SellerName, draft.ItemId, draft.Quantity, draft.Quantity,
                    draft.GoldAmount, draft.Pricing, null, null, null, draft.Deposit, draft.FeeRateBasisPoints,
                    draft.CreatedAt, draft.ExpiresAt, draft.Item);
                if (draft.Market == AuctionMarket.GoldConsignment) gold++;
                else if (draft.Category == AuctionRestockItemCategory.Equipment) equipment++;
                else if (draft.Category == AuctionRestockItemCategory.Material) material++;
                else consumable++;
            }
            var ids = await store.InsertRestockAsync(listings, cancellationToken).ConfigureAwait(false);
            for (var index = 0; index < listings.Length; index++)
                if (listings[index].Item is { IsPile: true } item)
                    await stock.StockAsync(ids[index], item, cancellationToken).ConfigureAwait(false);
        }
        var result = new AuctionRestockResult(removed, plan.Listings.Count, equipment, material, consumable, gold);
        if (removed > 0 || result.Inserted > 0)
            logger.LogInformation(
                "Auction restock: removed={Removed} inserted={Inserted} equipment={Equipment} material={Material} consumable={Consumable} gold={Gold}",
                result.Removed, result.Inserted, result.Equipment, result.Material, result.Consumable, result.Gold);
        return result;
    }
}
