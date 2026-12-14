using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Inventory;

internal sealed class CeraShopPurchaseRestrictionDomainService(ICharacterPurchaseRestrictionTable restrictions,
    ICharacterBuyRestrictTable legacy) : ICeraShopPurchaseRestrictionDomainService
{
    // ClientStatic: NOTI 0x0344 treats this timestamp as a permanent restriction.
    internal const int PermanentEnd = 2147439600;

    public async ValueTask<CeraShopRestrictionSnapshot> ReadAsync(CharacterId characterId, DateTimeOffset now, CancellationToken ct)
    {
        var old = await legacy.ReadByCharactersAsync([characterId.Value], ct).ConfigureAwait(false);
        var entries = new Dictionary<int, AccountCompatibilityEntryState>();
        foreach (var row in old.OrderBy(r => r.SortOrder))
            entries[row.EntryId] = new(row.EntryId, row.SentinelOrValue, row.Flag);
        var stored = await restrictions.ReadAsync(characterId, ct).ConfigureAwait(false);
        var nowUnix = now.ToUnixTimeSeconds();
        foreach (var row in stored)
        {
            if (row.RestrictionId <= 0 || row.EndsAtUnixSeconds <= 0 || row.EndsAtUnixSeconds > PermanentEnd
                || row.RemainingCount is < 0 or > byte.MaxValue)
                throw new InvalidDataException("Invalid persisted CERA purchase restriction.");
            if (row.EndsAtUnixSeconds == PermanentEnd || row.EndsAtUnixSeconds > nowUnix)
                entries[row.RestrictionId] = new(row.RestrictionId, row.EndsAtUnixSeconds, row.RemainingCount);
            else
                // ClientStatic: NOTI 0x0344 resets every PVF entry to its default MaxCount (0x00B23270) before applying items,
                // so omitting expired entries restores each item's own default limit (1 or N) accurately.
                entries.Remove(row.RestrictionId);
        }
        return new(entries.Values.OrderBy(r => r.EntryId).ToArray(), stored);
    }
}
