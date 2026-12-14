using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Pvp;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Settlement;

public sealed record DuelExperienceBookResult(OpeningInventoryReceipt Inventory, PvpRecordView Record);

public interface IDuelExperienceBookSettlementDomainService
{
    ValueTask<DuelExperienceBookResult> UseAsync(SelectedSessionIdentity session, BusinessSlot slot,
        DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct);
}
