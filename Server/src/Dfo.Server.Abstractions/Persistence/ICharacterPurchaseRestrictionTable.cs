using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Persistence;

public sealed record CharacterPurchaseRestrictionRow(int RestrictionId, int EndsAtUnixSeconds, int RemainingCount);

public interface ICharacterPurchaseRestrictionTable
{
    ValueTask<IReadOnlyList<CharacterPurchaseRestrictionRow>> ReadAsync(CharacterId characterId, CancellationToken ct);
    ValueTask<bool> TrySetAsync(CharacterId characterId, int restrictionId, int? expectedEnd, int? expectedRemaining, int end, int remaining, CancellationToken ct);
}
