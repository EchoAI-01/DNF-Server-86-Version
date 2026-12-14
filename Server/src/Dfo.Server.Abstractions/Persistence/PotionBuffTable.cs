using Dfo.Server.Abstractions.Content;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Abstractions.Persistence;

public sealed record PotionBuffRow(PotionBuffKind Kind, int ItemId, int BuffId, DateTimeOffset ExpiresAt);

public interface IPotionBuffTable
{
    ValueTask<IReadOnlyList<PotionBuffRow>> ReadAsync(CharacterId character, CancellationToken ct);
    ValueTask ReplaceAsync(CharacterId character, PotionBuffRow row, DateTimeOffset at, CancellationToken ct);
    ValueTask PruneAsync(CharacterId character, DateTimeOffset at, CancellationToken ct);
}
