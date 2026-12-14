using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

public sealed record PotionCharge(int BuffId, int Remaining);

public interface IPotionBuffDomainService
{
    ValueTask<IReadOnlyList<int>> RestoreAsync(SelectedSessionIdentity session, DateTimeOffset at, CancellationToken ct);
    bool HasActive(SelectedSessionIdentity session, Dfo.Server.Abstractions.Content.CountedPotionKind kind);
    PotionCharge? ConsumeClearPotion(SelectedSessionIdentity session, int dungeonLevel);
    int? ConsumeBossPotion(SelectedSessionIdentity session, Guid instance);
    int? ConsumeForClear(SelectedSessionIdentity session);
    void Track(SelectedSessionIdentity session, IReadOnlyList<PotionBuffRow> rows);
    IReadOnlyList<int> TakeExpired(SelectedSessionIdentity session, DateTimeOffset at);
}
