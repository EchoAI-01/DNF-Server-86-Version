using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Abstractions.Settlement;

public enum AwakeningCouponStage : byte { First = 1, Second = 2 }

public interface IAwakeningCouponSettlementDomainService
{
    ValueTask<QuestClearCouponResult> UseAsync(SelectedSessionIdentity session, BusinessSlot slot,
        AwakeningCouponStage stage, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct);
}
