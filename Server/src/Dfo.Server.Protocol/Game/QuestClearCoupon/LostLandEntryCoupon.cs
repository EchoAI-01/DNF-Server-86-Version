using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.UsageQuotas;

namespace Dfo.Server.Protocol.Game.QuestClearCoupon;

internal sealed class LostLandEntryCoupon(ILostLandEntryItemDomainService items, ICommandProjections projections,
    TimeProvider clock) : IQuestClearCouponAction
{
    internal const uint Restore = 59;
    internal const uint Add = 103;
    public bool RefreshItemUsage => true;
    public string Name => "LostLandEntry";
    public IReadOnlyCollection<uint> Actions => [Restore, Add];
    public IReadOnlyCollection<int> SourceItemIds => [10092903, 10093452, 10147358];

    public async ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line,
        IEffectFootprintRecorder footprint, CancellationToken ct) =>
        new QuestClearCouponReceipt(await items.UseAsync(line.Session, line.Source, line.Request.Action == Restore,
            clock.GetUtcNow(), footprint, ct).ConfigureAwait(false));

    public async ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct)
    {
        await line.CompleteAsync(projections, ((QuestClearCouponReceipt)settled).Inventory, [], ct).ConfigureAwait(false);
        await projections.ProjectAsync(new NotificationAudience.TheseSessions([line.Session]),
            new UsageQuotaViewChanged(line.Session.CharacterId, UsageQuotaFamily.LostLand), ct).ConfigureAwait(false);
        return true;
    }
}
