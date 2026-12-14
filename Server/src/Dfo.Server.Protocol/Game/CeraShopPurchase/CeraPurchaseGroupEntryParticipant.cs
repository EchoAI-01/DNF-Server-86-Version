using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Protocol.Game.SelectCharacter.Entry;
using Dfo.Server.Protocol.Game.StateSynchronization;

namespace Dfo.Server.Protocol.Game.CeraShopPurchase;

/// <summary>
/// Pushes account-once CERA shop purchase groups (NOTI 0x0044) during world entry with <c>Clear = true</c>,
/// including an empty clear frame (<c>01 00 00</c>) so switching accounts flushes A21's process-global vector.
/// </summary>
internal sealed class CeraPurchaseGroupEntryParticipant(ICeraShopPurchaseGroupDomainService purchaseGroups)
    : ISessionEntryParticipant
{
    public SessionEntrySlot Slot => SessionEntrySlots.BatchTail;

    public async ValueTask EnterAsync(ISessionEntryContext context, CancellationToken cancellationToken)
    {
        var groups = await purchaseGroups.ReadAsync(context.Session.AccountId, cancellationToken).ConfigureAwait(false);
        await context.Frames.RegisterAsync(
            new CeraPurchaseGroupHistoryMessage(Clear: true, groups),
            cancellationToken).ConfigureAwait(false);
    }
}
