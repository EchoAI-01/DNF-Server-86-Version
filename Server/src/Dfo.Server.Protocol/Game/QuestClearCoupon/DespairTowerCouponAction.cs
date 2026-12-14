using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Data.Inventory;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.QuestClearCoupon;

internal sealed class DespairTowerCouponAction(IDespairTowerCouponSettlementDomainService coupons,
    ICommandProjections projections, TimeProvider clock, ILogger<DespairTowerCouponAction> logger) : IQuestClearCouponAction
{
    private const uint Skip = 124;
    private const uint Elevator = 137;
    public string Name => "DespairTowerCoupon";
    public IReadOnlyCollection<uint> Actions => [Skip, Elevator];
    public bool RefreshItemUsage => true;
    public bool AcceptsOperands(uint reserved2, uint reserved3) => reserved2 < 100 && reserved3 == 0;
    private sealed record Settled(DespairTowerCouponResult Result) : QuestClearCouponSettlement;

    public async ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line,
        IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        var request = line.Request;
        if ((request.Action == Skip) != (request.Reserved2 == 0))
            throw new OpeningRejectedException(OpeningRejection.InvalidRequest, "Unexpected tower coupon operand.");
        return new Settled(await coupons.UseAsync(line.Session, line.Source,
            request.Action == Elevator ? request.Reserved2 : null, clock.GetUtcNow(), footprint, ct).ConfigureAwait(false));
    }

    public async ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct)
    {
        var result = ((Settled)settled).Result;
        logger.LogInformation("Despair tower coupon character={CharacterId} slot={Slot} action={Action} operand={Operand} nextFloor={NextFloor}",
            line.Session.CharacterId, line.Request.SourceSlot, line.Request.Action, line.Request.Reserved2, result.NextFloor);
        await line.CompleteAsync(projections, result.Inventory, null, ct).ConfigureAwait(false);
        return true;
    }
}
