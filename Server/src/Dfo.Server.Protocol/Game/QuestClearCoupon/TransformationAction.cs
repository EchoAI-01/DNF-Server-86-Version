using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Protocol.Game.StateSynchronization;

namespace Dfo.Server.Protocol.Game.QuestClearCoupon;

internal sealed class TransformationAction(ICharacterVisibleSessionDomainService visibility,
    IItemUseEffectDomainService items, ICommandProjections projections,
    TimeProvider clock) : IQuestClearCouponAction
{
    private sealed record Settled(TransformationReceipt Receipt) : QuestClearCouponSettlement;

    private const uint DungeonRidable = 85;
    private const uint TownMonster = 111;
    public string Name => "Transformation";
    public IReadOnlyCollection<uint> Actions => [DungeonRidable, TownMonster];

    public async ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line,
        IEffectFootprintRecorder footprint, CancellationToken ct) =>
        new Settled(await items.UseTransformationAsync(line.Session, line.Source,
            line.Request.Action == TownMonster ? TransformationKind.TownMonster : TransformationKind.DungeonRidable,
            clock.GetUtcNow(), footprint, ct).ConfigureAwait(false));

    public async ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct)
    {
        // The client needs the original slot to resolve the model before the absolute inventory update.
        var receipt = ((Settled)settled).Receipt;
        await line.CompleteAsync(projections, receipt.Inventory,
            receipt.Buff is { } buff ? CharacterBuffs.OneMatchBuffFrames.For(buff) : [], ct).ConfigureAwait(false);
        if (line.Request.Action == TownMonster)
            await projections.ProjectAsync(new NotificationAudience.TheseSessions(visibility.Resolve(line.Session)),
                new CharacterUserStateRefresh(line.Session, PublicOnly: true), ct).ConfigureAwait(false);
        return true;
    }
}
