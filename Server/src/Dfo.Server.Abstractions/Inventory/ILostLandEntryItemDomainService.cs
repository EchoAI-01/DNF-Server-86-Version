using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Inventory;

public interface ILostLandEntryItemDomainService
{
    ValueTask<OpeningInventoryReceipt> UseAsync(SelectedSessionIdentity session, BusinessSlot slot, bool restore,
        DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken ct);
}
