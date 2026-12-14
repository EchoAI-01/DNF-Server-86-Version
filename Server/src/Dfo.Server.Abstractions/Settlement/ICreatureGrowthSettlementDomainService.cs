using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Settlement;

public sealed record CreatureGrowthResult(OpeningInventoryReceipt Inventory, int Cost, int Before, int After);

public interface ICreatureGrowthSettlementDomainService
{
    ValueTask<CreatureGrowthResult> UseAsync(SelectedSessionIdentity session, BusinessSlot source, int petSlot,
        int choice, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct);
}
