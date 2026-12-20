using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Data.Auction;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Auction;

/// <summary>
/// House-owned auction stock: a restocked pile is created by the item lifecycle and handed to the
/// listing's custody; removed stock is taken back and deleted through the same lifecycle. Listing
/// rows stay with the auction store, and both sides share the caller's transaction.
/// </summary>
internal sealed class AuctionHouseStockDomainService(
    IItemDomainStore items,
    IItemLifecycleDomainService lifecycle,
    IDomainTransactionAccessor transactions)
{
    public async ValueTask StockAsync(AuctionListingId listing, ItemSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (snapshot is not { IsPile: true } || snapshot.ItemUid is not null)
            throw new InvalidOperationException("House stock enters custody as a new pile without an existing identity.");
        var record = await lifecycle.CreateAsync(snapshot, cancellationToken).ConfigureAwait(false);
        await Custody().AcceptAuctionLotAsync(listing, record, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask DestroyAsync(AuctionListing listing, CancellationToken cancellationToken)
    {
        // House equipment has no custody row: its display snapshot becomes a real item only when a
        // buyer receives it. A restocked stackable always has custody until it is removed.
        if (listing.Item is not { IsPile: true }) return;
        var record = await Custody().TakeAuctionLotAsync(listing.Id, null, cancellationToken).ConfigureAwait(false);
        await lifecycle.DeleteItemAsync(record, cancellationToken).ConfigureAwait(false);
    }

    private IAuctionItemCustodySession Custody() =>
        items.SessionIn(transactions.Current
                ?? throw new InvalidOperationException("Auction stock custody requires the item transaction."))
            as IAuctionItemCustodySession ?? throw new InvalidOperationException("This item store has no auction custody.");
}
