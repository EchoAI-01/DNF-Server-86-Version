using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Characters;
using Dfo.Server.Persistence.Database;

namespace Dfo.Server.Persistence.Inventory;

internal sealed class SqlitePotionBuffTable(SqliteDatabase database) : IPotionBuffTable
{
    public ValueTask<IReadOnlyList<PotionBuffRow>> ReadAsync(CharacterId character, CancellationToken ct) =>
        database.ReadAllAsync(
            """
            SELECT kind, item_id, buff_id, expires_at_utc_ticks
            FROM character_potion_buffs WHERE character_id = @character ORDER BY kind;
            """, SqliteOwner.Character(character.Value), p => p.AddWithValue("@character", character.Value),
            r => new PotionBuffRow((PotionBuffKind)r.GetInt32(0), r.GetInt32(1), r.GetInt32(2),
                new DateTimeOffset(r.GetInt64(3), TimeSpan.Zero)), ct);

    public async ValueTask PruneAsync(CharacterId character, DateTimeOffset at, CancellationToken ct) =>
        _ = await database.ExecuteAsync(
            "DELETE FROM character_potion_buffs WHERE character_id = @character AND expires_at_utc_ticks <= @at;",
            p =>
            {
                p.AddWithValue("@character", character.Value);
                p.AddWithValue("@at", at.UtcTicks);
            }, ct).ConfigureAwait(false);

    public async ValueTask ReplaceAsync(CharacterId character, PotionBuffRow row, DateTimeOffset at, CancellationToken ct)
    {
        await PruneAsync(character, at, ct).ConfigureAwait(false);
        await database.ExecuteAsync(
            """
            INSERT INTO character_potion_buffs(character_id, kind, item_id, buff_id, expires_at_utc_ticks)
            VALUES (@character, @kind, @item, @buff, @end)
            ON CONFLICT(character_id, kind) DO UPDATE SET item_id = excluded.item_id,
                buff_id = excluded.buff_id, expires_at_utc_ticks = excluded.expires_at_utc_ticks;
            """, p =>
            {
                p.AddWithValue("@character", character.Value);
                p.AddWithValue("@kind", (int)row.Kind);
                p.AddWithValue("@item", row.ItemId);
                p.AddWithValue("@buff", row.BuffId);
                p.AddWithValue("@end", row.ExpiresAt.UtcTicks);
            }, ct).ConfigureAwait(false);
    }
}
