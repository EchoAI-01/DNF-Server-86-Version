using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Protocol.Game.PvpBattle;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.QuestClearCoupon;

internal sealed class DuelExperienceBookAction(IDuelExperienceBookSettlementDomainService books,
    ICommandProjections projections, TimeProvider clock, ILogger<DuelExperienceBookAction> logger) : IQuestClearCouponAction
{
    public const uint AddMileage = 72;
    public string Name => "DuelExperienceBook";
    public IReadOnlyCollection<uint> Actions => [AddMileage];
    private sealed record Settled(DuelExperienceBookResult Result) : QuestClearCouponSettlement;

    public async ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line,
        IEffectFootprintRecorder footprint, CancellationToken ct) =>
        new Settled(await books.UseAsync(line.Session, line.Source, clock.GetUtcNow(), footprint, ct).ConfigureAwait(false));

    public async ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct)
    {
        var result = ((Settled)settled).Result;
        logger.LogInformation("Duel experience book character={CharacterId} slot={Slot} grade={Grade} experience={Experience}",
            line.Session.CharacterId, line.Request.SourceSlot, result.Record.Grade, result.Record.Experience);
        await line.CompleteAsync(projections, result.Inventory, [new PvpRecordMessage(result.Record)], ct).ConfigureAwait(false);
        return true;
    }
}
