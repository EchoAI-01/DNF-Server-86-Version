using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Settlement;

public sealed record DespairTowerCouponResult(OpeningInventoryReceipt Inventory, int NextFloor);

public interface IDespairTowerCouponSettlementDomainService
{
    ValueTask<DespairTowerCouponResult> UseAsync(SelectedSessionIdentity session, BusinessSlot slot,
        uint? requestedClearedFloor, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct);
}
