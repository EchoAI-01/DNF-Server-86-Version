using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Characters;
using Dfo.Server.Persistence.Database;

namespace Dfo.Server.Persistence.Characters;

internal sealed class SqliteCharacterPurchaseRestrictionTable(SqliteDatabase database) : ICharacterPurchaseRestrictionTable
{
    public ValueTask<IReadOnlyList<CharacterPurchaseRestrictionRow>> ReadAsync(CharacterId characterId, CancellationToken ct) =>
        database.ReadAllAsync(
            "SELECT restriction_id,end_time,remaining_count FROM character_purchase_restrictions WHERE character_id=$owner ORDER BY restriction_id",
            p => p.AddWithValue("$owner", characterId.Value),
            r => new CharacterPurchaseRestrictionRow(r.GetInt32(0), r.GetInt32(1), r.GetInt32(2)),
            ct);

    public async ValueTask<bool> TrySetAsync(CharacterId characterId, int restrictionId, int? expectedEnd, int? expectedRemaining, int end, int remaining, CancellationToken ct)
    {
        var sql = expectedEnd is null
            ? "INSERT INTO character_purchase_restrictions(character_id,restriction_id,end_time,remaining_count) VALUES($owner,$id,$end,$remaining) ON CONFLICT(character_id,restriction_id) DO NOTHING"
            : "UPDATE character_purchase_restrictions SET end_time=$end,remaining_count=$remaining WHERE character_id=$owner AND restriction_id=$id AND end_time=$expectedEnd AND remaining_count=$expectedRemaining";
        return await database.ExecuteAsync(sql, p =>
        {
            p.AddWithValue("$owner", characterId.Value);
            p.AddWithValue("$id", restrictionId);
            p.AddWithValue("$end", end);
            p.AddWithValue("$remaining", remaining);
            if (expectedEnd is { } expEnd)
            {
                p.AddWithValue("$expectedEnd", expEnd);
                p.AddWithValue("$expectedRemaining", expectedRemaining ?? throw new ArgumentNullException(nameof(expectedRemaining)));
            }
        }, ct).ConfigureAwait(false) == 1;
    }
}
