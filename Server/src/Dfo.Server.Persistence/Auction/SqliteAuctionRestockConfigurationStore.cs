using Dfo.Server.Abstractions.Auction;
using Dfo.Server.Data.Auction;
using Dfo.Server.Persistence.Database;

namespace Dfo.Server.Persistence.Auction;

/// <summary>The one-row <c>auction_restock_settings</c> table.</summary>
internal sealed class SqliteAuctionRestockConfigurationStore(SqliteDatabase database) : IAuctionRestockConfigurationStore
{
    public async ValueTask AcquireWriteAsync(CancellationToken cancellationToken) =>
        _ = await database.ExecuteAsync("UPDATE auction_restock_settings SET revision=revision WHERE 0;", _ => { }, cancellationToken);

    public ValueTask<AuctionRestockStoredDocument?> ReadAsync(CancellationToken cancellationToken) =>
        database.ReadFirstAsync("SELECT revision,input,updated_at,updated_by FROM auction_restock_settings WHERE id=1;", _ => { },
            r => new AuctionRestockStoredDocument(r.GetInt64(0), r.GetString(1),
                DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)), r.GetString(3)), cancellationToken);

    public async ValueTask<bool> SaveAsync(long expectedRevision, string input, DateTimeOffset at, string actor,
        CancellationToken cancellationToken) =>
        await database.ExecuteAsync("""
            INSERT INTO auction_restock_settings(id,revision,input,updated_at,updated_by)
            SELECT 1,1,@input,@at,@actor WHERE @revision=0 ON CONFLICT(id) DO NOTHING;
            UPDATE auction_restock_settings SET revision=revision+1,input=@input,updated_at=@at,updated_by=@actor
            WHERE id=1 AND revision=@revision AND @revision>0;
            """, p =>
        {
            p.AddWithValue("@revision", expectedRevision);
            p.AddWithValue("@input", input);
            p.AddWithValue("@at", at.ToUnixTimeMilliseconds());
            p.AddWithValue("@actor", actor);
        }, cancellationToken).ConfigureAwait(false) == 1;
}
