using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Protocol.Game.QuestClearCoupon;

namespace Dfo.Server.Protocol.Game.Warehouse;

internal sealed class AccountCargoUpgradeCoupon(IInventoryExpansionDomainService expansion, ICommandProjections projections,
    TimeProvider clock) : IQuestClearCouponAction
{
    private sealed record Settlement(InventoryExpansionReceipt Receipt) : QuestClearCouponSettlement;

    public string Name => "AccountCargoUpgrade";
    public IReadOnlyCollection<uint> Actions => [145];

    public async ValueTask<QuestClearCouponSettlement> UseAsync(QuestClearCouponLine line, IEffectFootprintRecorder footprint,
        CancellationToken ct)
    {
        footprint.DemandEffects(new(line.Session.AccountId, line.Session.CharacterId, line.Session));
        var result = await expansion.UseItemAsync(line.Session, line.Source, InventoryExpansionKind.AccountCargo,
            clock.GetUtcNow(), ct).ConfigureAwait(false);
        if (result.Receipt is not { } receipt)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Account cargo upgrade unavailable.");
        return new Settlement(receipt);
    }

    public async ValueTask<bool> ProjectAsync(QuestClearCouponLine line, QuestClearCouponSettlement settled, CancellationToken ct)
    {
        await projections.ProjectAsync(new NotificationAudience.TheseSessions([line.Session]),
            new WarehouseChanged(0x0132, ((Settlement)settled).Receipt, line.Accepted), ct).ConfigureAwait(false);
        return true;
    }
}
