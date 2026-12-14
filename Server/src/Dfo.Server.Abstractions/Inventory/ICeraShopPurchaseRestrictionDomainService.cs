using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Inventory;

public sealed record CeraShopRestrictionSnapshot(IReadOnlyList<AccountCompatibilityEntryState> Entries,
    IReadOnlyList<CharacterPurchaseRestrictionRow> Stored);

public interface ICeraShopPurchaseRestrictionDomainService
{
    ValueTask<CeraShopRestrictionSnapshot> ReadAsync(CharacterId characterId, DateTimeOffset now, CancellationToken ct);
}
