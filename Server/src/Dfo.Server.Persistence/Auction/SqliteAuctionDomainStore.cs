using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Persistence.Database;
using Dfo.Server.Persistence.Inventory;
using Microsoft.Data.Sqlite;

namespace Dfo.Server.Persistence.Auction;

/// <summary>The <c>auction_listings</c> and <c>auction_trades</c> tables.</summary>
/// <remarks>
/// Every move out of <see cref="AuctionListingState.Active"/> is guarded by the row still being
/// active, so a listing reaches one final state once. Times are stored as Unix seconds.
/// </remarks>
internal sealed class SqliteAuctionDomainStore(SqliteDatabase database) : IAuctionDomainStore
{
    // The live item's count belongs to custody. Final listings retain the count at closure;
    // a gold tier has no item custody and keeps its original quantity. House-owned equipment has
    // no custody row: its display snapshot is the only item record until a buyer's mail creates
    // the real instance, so it keeps its listed quantity too.
    private static readonly string CurrentQuantity = $"""
        CASE
            WHEN state<>0 THEN quantity_at_close
            WHEN market=1 THEN quantity_initial
            WHEN EXISTS(SELECT 1 FROM auction_custody c WHERE c.listing_id=auction_listings.listing_id AND c.item_id=auction_listings.item_id)
                THEN (SELECT c.item_count FROM auction_custody c WHERE c.listing_id=auction_listings.listing_id AND c.item_id=auction_listings.item_id)
            WHEN seller_character_id BETWEEN {AuctionBotSellers.FirstCharacterId} AND {AuctionBotSellers.LastCharacterId}
                THEN quantity_initial
            ELSE NULL
        END
        """;
    private static readonly string Columns = $"""
        listing_id,market,state,seller_character_id,seller_account_id,seller_name,item_id,quantity_initial,
        {CurrentQuantity},gold_amount,start_price,buyout_price,unit_price,current_bid,top_bidder_character_id,
        top_bidder_account_id,deposit,fee_rate_bp,created_at,expires_at,display_core
        """;

    private const string InsertListingSql = """
        INSERT INTO auction_listings(market,state,seller_character_id,seller_account_id,seller_name,item_id,
            quantity_initial,gold_amount,start_price,buyout_price,unit_price,deposit,fee_rate_bp,
            created_at,expires_at,display_core)
        VALUES(@market,0,@seller,@account,@name,@item,@quantity,@gold,@start,@buyout,@unit,@deposit,@fee,
            @created,@expires,@core)
        RETURNING listing_id;
        """;
    private const string InsertStackableCustodySql = """
        INSERT INTO auction_custody(listing_id,kind,item_uid,item_id,item_count,item_core)
        VALUES(@listing,'stackable',0,@item,@count,@core);
        """;

    public async ValueTask<AuctionListingId> InsertAsync(AuctionListing listing, CancellationToken cancellationToken)
    {
        long id = 0;
        await database.WriteAsync(async (command, token) =>
        {
            command.CommandText = InsertListingSql;
            BindListing(command, listing);
            id = Convert.ToInt64(await command.ExecuteScalarAsync(token).ConfigureAwait(false));
        }, cancellationToken).ConfigureAwait(false);
        if (NeedsStackableCustody(listing))
            await InsertStackableCustodyAsync(id, listing, cancellationToken).ConfigureAwait(false);
        return new AuctionListingId(id);
    }

    public async ValueTask<int> InsertRestockAsync(IReadOnlyList<AuctionListing> listings, CancellationToken cancellationToken)
    {
        if (listings.Count == 0) return 0;
        if (listings.Any(listing => !AuctionBotSellers.IsBot(listing.Seller)))
            throw new ArgumentException("Restock listings must use the reserved bot seller band.", nameof(listings));
        var written = 0;
        await database.WriteAsync(async (command, token) =>
        {
            foreach (var listing in listings)
            {
                token.ThrowIfCancellationRequested();
                command.CommandText = InsertListingSql;
                BindListing(command, listing);
                var id = Convert.ToInt64(await command.ExecuteScalarAsync(token).ConfigureAwait(false));
                if (NeedsStackableCustody(listing))
                {
                    command.CommandText = InsertStackableCustodySql;
                    command.Parameters.Clear();
                    command.Parameters.AddWithValue("@listing", id);
                    command.Parameters.AddWithValue("@item", listing.ItemId);
                    command.Parameters.AddWithValue("@count", listing.QuantityInitial);
                    command.Parameters.AddWithValue("@core", ListingCore(listing));
                    await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
                }
                written++;
            }
        }, cancellationToken).ConfigureAwait(false);
        return written;
    }

    private static void BindListing(SqliteCommand command, AuctionListing listing)
    {
        var p = command.Parameters;
        p.Clear();
        p.AddWithValue("@market", (int)listing.Market);
        p.AddWithValue("@seller", listing.Seller.Value);
        p.AddWithValue("@account", listing.SellerAccount.Value);
        p.AddWithValue("@name", listing.SellerName);
        p.AddWithValue("@item", listing.ItemId);
        p.AddWithValue("@quantity", listing.QuantityInitial);
        p.AddWithValue("@gold", listing.GoldAmount);
        p.AddWithValue("@start", (object?)listing.Pricing.StartPrice ?? DBNull.Value);
        p.AddWithValue("@buyout", (object?)listing.Pricing.BuyoutPrice ?? DBNull.Value);
        p.AddWithValue("@unit", (object?)listing.Pricing.UnitPrice ?? DBNull.Value);
        p.AddWithValue("@deposit", listing.Deposit);
        p.AddWithValue("@fee", listing.FeeRateBasisPoints);
        p.AddWithValue("@created", listing.CreatedAt.ToUnixTimeSeconds());
        p.AddWithValue("@expires", listing.ExpiresAt.ToUnixTimeSeconds());
        p.AddWithValue("@core", listing.Item is { } item ? InventoryItemCore.Encode(item.ToCore()) : DBNull.Value);
    }

    private static bool NeedsStackableCustody(AuctionListing listing) =>
        AuctionBotSellers.IsBot(listing.Seller) && listing.Market == AuctionMarket.Items
            && listing.Item is { IsPile: true };

    private static byte[] ListingCore(AuctionListing listing) =>
        InventoryItemCore.Encode(((listing.Item ?? throw new InvalidDataException("A restock stackable listing has no item snapshot."))
            with { Count = listing.QuantityInitial }).ToCore());

    private async ValueTask InsertStackableCustodyAsync(long listingId, AuctionListing listing, CancellationToken cancellationToken) =>
        _ = await database.ExecuteAsync(InsertStackableCustodySql, p =>
        {
            p.AddWithValue("@listing", listingId);
            p.AddWithValue("@item", listing.ItemId);
            p.AddWithValue("@count", listing.QuantityInitial);
            p.AddWithValue("@core", ListingCore(listing));
        }, cancellationToken).ConfigureAwait(false);

    public ValueTask<AuctionListing?> FindAsync(AuctionListingId listing, CancellationToken cancellationToken) =>
        database.ReadFirstAsync($"SELECT {Columns} FROM auction_listings WHERE listing_id=@id",
            p => p.AddWithValue("@id", listing.Value), Read, cancellationToken);

    public async ValueTask<int> CountActiveAsync(CharacterId seller, AuctionMarket market, CancellationToken cancellationToken) =>
        (await database.ReadAllAsync(
            "SELECT COUNT(*) FROM auction_listings WHERE seller_character_id=@seller AND market=@market AND state=0",
            p => { p.AddWithValue("@seller", seller.Value); p.AddWithValue("@market", (int)market); },
            r => r.GetInt32(0), cancellationToken).ConfigureAwait(false))[0];

    public async ValueTask<IReadOnlyDictionary<int, int>> CountActiveByItemAsync(AuctionMarket market, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var rows = await database.ReadAllAsync(
            "SELECT item_id,COUNT(*) FROM auction_listings WHERE market=@market AND state=0 AND expires_at>@now GROUP BY item_id",
            p => { p.AddWithValue("@market", (int)market); p.AddWithValue("@now", now.ToUnixTimeSeconds()); },
            r => (ItemId: r.GetInt32(0), Count: r.GetInt32(1)), cancellationToken).ConfigureAwait(false);
        return rows.ToDictionary(row => row.ItemId, row => row.Count);
    }

    public async ValueTask<IReadOnlyDictionary<int, int>> CountActiveByBotSellerAsync(DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var rows = await database.ReadAllAsync($"""
            SELECT seller_character_id,COUNT(*) FROM auction_listings
            WHERE state=0 AND expires_at>@now AND seller_character_id BETWEEN @first AND @last
            GROUP BY seller_character_id
            """,
            p =>
            {
                p.AddWithValue("@now", now.ToUnixTimeSeconds());
                p.AddWithValue("@first", AuctionBotSellers.FirstCharacterId);
                p.AddWithValue("@last", AuctionBotSellers.LastCharacterId);
            }, r => (Seller: r.GetInt32(0), Count: r.GetInt32(1)), cancellationToken).ConfigureAwait(false);
        return rows.ToDictionary(row => row.Seller, row => row.Count);
    }

    public async ValueTask<int> DeleteExpiredBotsAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        var cutoff = before.ToUnixTimeSeconds();
        _ = await database.ExecuteAsync($"""
            DELETE FROM auction_custody WHERE listing_id IN (
                SELECT listing_id FROM auction_listings
                WHERE seller_character_id BETWEEN @first AND @last AND expires_at<=@before AND state IN (0,3))
            """,
            p => BindBotCutoff(p, cutoff), cancellationToken).ConfigureAwait(false);
        return await database.ExecuteAsync($"""
            DELETE FROM auction_listings
            WHERE seller_character_id BETWEEN @first AND @last AND expires_at<=@before AND state IN (0,3)
            """,
            p => BindBotCutoff(p, cutoff), cancellationToken).ConfigureAwait(false);
    }

    private static void BindBotCutoff(SqliteParameterCollection p, long cutoff)
    {
        p.AddWithValue("@first", AuctionBotSellers.FirstCharacterId);
        p.AddWithValue("@last", AuctionBotSellers.LastCharacterId);
        p.AddWithValue("@before", cutoff);
    }

    public async ValueTask<AuctionRestockLiveSummary> ReadRestockSummaryAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await database.ReadFirstAsync("""
            WITH active AS (
                SELECT market,item_id,unit_price,seller_character_id
                FROM auction_listings
                WHERE state=0 AND expires_at>@now AND seller_character_id BETWEEN @first AND @last
            )
            SELECT
                (SELECT COUNT(*) FROM active WHERE market=0 AND unit_price IS NULL),
                (SELECT COUNT(*) FROM active WHERE market=0 AND unit_price IS NOT NULL),
                (SELECT COUNT(*) FROM active WHERE market=1),
                (SELECT COUNT(DISTINCT seller_character_id) FROM active),
                (SELECT COALESCE(MAX(c),0) FROM (SELECT COUNT(*) c FROM active GROUP BY seller_character_id))
            """,
            p =>
            {
                p.AddWithValue("@now", now.ToUnixTimeSeconds());
                p.AddWithValue("@first", AuctionBotSellers.FirstCharacterId);
                p.AddWithValue("@last", AuctionBotSellers.LastCharacterId);
            },
            r => new AuctionRestockLiveSummary(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4)),
            cancellationToken) ?? throw new InvalidDataException("Auction restock summary query returned no row.");

    public async ValueTask<int> DeleteActiveBotListingsAsync(IReadOnlyList<int>? itemIds, AuctionMarket? market,
        CancellationToken cancellationToken)
    {
        var ids = itemIds?.Distinct().Where(id => id > 0).ToArray();
        if (ids is { Length: 0 }) return 0;
        var inClause = ids is { Length: > 0 }
            ? " AND item_id IN (" + string.Join(',', ids.Select((_, index) => "@i" + index)) + ")"
            : string.Empty;
        var marketClause = market is null ? string.Empty : " AND market=@market";
        void Bind(SqliteParameterCollection p)
        {
            p.AddWithValue("@first", AuctionBotSellers.FirstCharacterId);
            p.AddWithValue("@last", AuctionBotSellers.LastCharacterId);
            if (market is { } m) p.AddWithValue("@market", (int)m);
            if (ids is { Length: > 0 })
                for (var index = 0; index < ids.Length; index++) p.AddWithValue("@i" + index, ids[index]);
        }
        var filter = $"seller_character_id BETWEEN @first AND @last AND state=0{marketClause}{inClause}";
        _ = await database.ExecuteAsync($"DELETE FROM auction_custody WHERE listing_id IN (SELECT listing_id FROM auction_listings WHERE {filter})",
            Bind, cancellationToken).ConfigureAwait(false);
        return await database.ExecuteAsync($"DELETE FROM auction_listings WHERE {filter}", Bind, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<bool> SetBidAsync(AuctionListingId listing, long amount, CharacterId bidder, AccountId bidderAccount,
        CancellationToken cancellationToken) =>
        await database.ExecuteAsync("""
            UPDATE auction_listings SET current_bid=@amount,top_bidder_character_id=@bidder,top_bidder_account_id=@account
            WHERE listing_id=@id AND state=0
            """,
            p =>
            {
                p.AddWithValue("@id", listing.Value); p.AddWithValue("@amount", amount);
                p.AddWithValue("@bidder", bidder.Value); p.AddWithValue("@account", bidderAccount.Value);
            }, cancellationToken).ConfigureAwait(false) == 1;

    public async ValueTask<bool> CloseAsync(AuctionListingId listing, AuctionListingState state, DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        if (state == AuctionListingState.Active) throw new ArgumentOutOfRangeException(nameof(state));
        return await database.ExecuteAsync(
            $"UPDATE auction_listings SET state=@state,closed_at=@at,quantity_at_close=({CurrentQuantity}) WHERE listing_id=@id AND state=0",
            p =>
            {
                p.AddWithValue("@id", listing.Value); p.AddWithValue("@state", (int)state);
                p.AddWithValue("@at", at.ToUnixTimeSeconds());
            }, cancellationToken).ConfigureAwait(false) == 1;
    }

    public async ValueTask RecordTradeAsync(AuctionListing listing, int quantity, long price, long fee, CharacterId buyer,
        DateTimeOffset at, CancellationToken cancellationToken) =>
        _ = await database.ExecuteAsync("""
            INSERT INTO auction_trades(listing_id,market,item_id,quantity,price,fee,seller_character_id,buyer_character_id,settled_at)
            VALUES(@listing,@market,@item,@quantity,@price,@fee,@seller,@buyer,@at)
            """,
            p =>
            {
                p.AddWithValue("@listing", listing.Id.Value); p.AddWithValue("@market", (int)listing.Market);
                p.AddWithValue("@item", listing.ItemId); p.AddWithValue("@quantity", quantity);
                p.AddWithValue("@price", price); p.AddWithValue("@fee", fee);
                p.AddWithValue("@seller", listing.Seller.Value); p.AddWithValue("@buyer", buyer.Value);
                p.AddWithValue("@at", at.ToUnixTimeSeconds());
            }, cancellationToken).ConfigureAwait(false);

    public ValueTask<IReadOnlyList<AuctionListingId>> DueAsync(DateTimeOffset now, int limit, CancellationToken cancellationToken) =>
        database.ReadAllAsync("""
            SELECT listing_id FROM auction_listings
            WHERE state=0 AND expires_at<=@now AND seller_character_id NOT BETWEEN @first AND @last
            ORDER BY expires_at,listing_id LIMIT @limit
            """,
            p =>
            {
                p.AddWithValue("@now", now.ToUnixTimeSeconds());
                p.AddWithValue("@limit", limit);
                p.AddWithValue("@first", AuctionBotSellers.FirstCharacterId);
                p.AddWithValue("@last", AuctionBotSellers.LastCharacterId);
            },
            r => new AuctionListingId(r.GetInt64(0)), cancellationToken);

    public async ValueTask<IReadOnlyList<AuctionListing>> ActiveAsync(AuctionMarket market, IReadOnlyList<int>? itemIds,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var filter = itemIds is { Count: > 0 }
            ? " AND item_id IN (" + string.Join(',', itemIds.Distinct().Select((_, index) => "@i" + index)) + ")"
            : string.Empty;
        return await database.ReadAllAsync(
            $"SELECT {Columns} FROM auction_listings WHERE market=@market AND state=0 AND expires_at>@now{filter} ORDER BY listing_id",
            p =>
            {
                p.AddWithValue("@market", (int)market); p.AddWithValue("@now", now.ToUnixTimeSeconds());
                if (itemIds is { Count: > 0 })
                {
                    var index = 0;
                    foreach (var item in itemIds.Distinct()) p.AddWithValue("@i" + index++, item);
                }
            }, Read, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask<IReadOnlyList<AuctionListing>> ActiveBySellerAsync(CharacterId seller, AuctionMarket market, int limit,
        CancellationToken cancellationToken) =>
        database.ReadAllAsync(
            $"SELECT {Columns} FROM auction_listings WHERE seller_character_id=@who AND market=@market AND state=0 ORDER BY listing_id LIMIT @limit",
            p => { p.AddWithValue("@who", seller.Value); p.AddWithValue("@market", (int)market); p.AddWithValue("@limit", limit); },
            Read, cancellationToken);

    public ValueTask<IReadOnlyList<AuctionListing>> ActiveByTopBidderAsync(CharacterId bidder, AuctionMarket market, int limit,
        CancellationToken cancellationToken) =>
        database.ReadAllAsync(
            $"SELECT {Columns} FROM auction_listings WHERE top_bidder_character_id=@who AND market=@market AND state=0 ORDER BY listing_id LIMIT @limit",
            p => { p.AddWithValue("@who", bidder.Value); p.AddWithValue("@market", (int)market); p.AddWithValue("@limit", limit); },
            Read, cancellationToken);

    public async ValueTask<(long Price, long Quantity)> TradedSinceAsync(AuctionMarket market, int itemId, DateTimeOffset since,
        CancellationToken cancellationToken) =>
        (await database.ReadAllAsync("""
            SELECT COALESCE(SUM(price),0),COALESCE(SUM(quantity),0) FROM auction_trades
            WHERE market=@market AND item_id=@item AND settled_at>=@since
            """,
            p =>
            {
                p.AddWithValue("@market", (int)market); p.AddWithValue("@item", itemId);
                p.AddWithValue("@since", since.ToUnixTimeSeconds());
            },
            r => (r.GetInt64(0), r.GetInt64(1)), cancellationToken).ConfigureAwait(false))[0];

    public async ValueTask<bool> HasActiveObligationsAsync(CharacterId character, CancellationToken cancellationToken) =>
        (await database.ReadAllAsync("""
            SELECT EXISTS(SELECT 1 FROM auction_listings WHERE state=0
                AND (seller_character_id=@who OR top_bidder_character_id=@who))
            """, p => p.AddWithValue("@who", character.Value), r => r.GetInt32(0), cancellationToken).ConfigureAwait(false))[0] != 0;

    private static AuctionListing Read(SqliteDataReader r)
    {
        if (r.IsDBNull(8)) throw new InvalidDataException($"Auction listing {r.GetInt64(0)} has no authoritative quantity.");
        var quantity = r.GetInt32(8);
        var buyout = (AuctionMarket)r.GetInt32(1) == AuctionMarket.Items && Nullable(r, 12) is { } unit
            ? checked(unit * quantity) : Nullable(r, 11);
        return new(
        new AuctionListingId(r.GetInt64(0)),
        (AuctionMarket)r.GetInt32(1),
        (AuctionListingState)r.GetInt32(2),
        new CharacterId(r.GetInt32(3)),
        new AccountId(r.GetInt32(4)),
        (byte[])r.GetValue(5),
        r.GetInt32(6),
        r.GetInt32(7),
        r.GetInt32(8),
        r.GetInt32(9),
        new AuctionPricing(Nullable(r, 10), buyout, Nullable(r, 12)),
        Nullable(r, 13),
        r.IsDBNull(14) ? null : new CharacterId(r.GetInt32(14)),
        r.IsDBNull(15) ? null : new AccountId(r.GetInt32(15)),
        r.GetInt32(16),
        r.GetInt32(17),
        DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(18)),
        DateTimeOffset.FromUnixTimeSeconds(r.GetInt64(19)),
        r.IsDBNull(20) ? null : Shown(InventoryItemCore.Decode((byte[])r.GetValue(20)), r.GetInt32(7)));
    }

    /// <summary>A pile was stored with its listed count as the core value; equipment keeps its instance value.</summary>
    private static ItemSnapshot Shown(InventoryItemCoreState core, int quantityInitial) =>
        ItemSnapshot.FromCore(core, isPile: core.Value == quantityInitial);

    private static long? Nullable(SqliteDataReader r, int ordinal) => r.IsDBNull(ordinal) ? null : r.GetInt64(ordinal);
}
