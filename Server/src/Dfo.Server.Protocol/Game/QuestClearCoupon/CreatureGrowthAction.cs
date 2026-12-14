using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Settlement;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.QuestClearCoupon;

internal sealed class CreatureGrowthAction(ICreatureGrowthSettlementDomainService growth, ICommandProjections projections,
    TimeProvider clock, ILogger<CreatureGrowthAction> logger) : IQuestClearCouponAction
{
    public const uint Grow = 106;
    public string Name => "CreatureGrowth";
    public IReadOnlyCollection<uint> Actions => [Grow];
    public bool AcceptsOperands(uint reserved2, uint reserved3) => reserved2 <= 139 && reserved3 <= int.MaxValue;
    private sealed record Settled(CreatureGrowthResult Result) : QuestClearCouponSettlement;

    public async ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line,
        IEffectFootprintRecorder footprint, CancellationToken ct) =>
        new Settled(await growth.UseAsync(line.Session, line.Source, (int)line.Request.Reserved2,
            (int)line.Request.Reserved3, clock.GetUtcNow(), footprint, ct).ConfigureAwait(false));

    public async ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct)
    {
        var result = ((Settled)settled).Result;
        logger.LogInformation("Creature growth character={Character} slot={Slot} pet={Pet} choice={Choice} cost={Cost} {Before}->{After}",
            line.Session.CharacterId, line.Request.SourceSlot, line.Request.Reserved2, line.Request.Reserved3,
            result.Cost, result.Before, result.After);
        await line.CompleteAsync(projections, result.Inventory, [], ct).ConfigureAwait(false);
        return true;
    }
}
