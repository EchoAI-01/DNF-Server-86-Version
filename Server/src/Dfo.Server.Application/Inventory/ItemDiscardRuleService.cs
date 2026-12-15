using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal sealed class ItemDiscardRuleService(IMailItemDefinitionSource attachTypes) : IItemDiscardRuleService
{
    public ItemDiscardRejection ValidateRequest(
        BusinessSlot slot,
        byte entryCount,
        ushort operationType,
        int itemId,
        int count) =>
        (slot.Space.IsCarriedItemSpace() || slot.Space == BusinessInventorySpace.SharedMaterial)
        && entryCount == 1
        && operationType == 1
        && itemId > 0
        && count > 0
            ? ItemDiscardRejection.None
            : ItemDiscardRejection.InvalidRequest;

    public async ValueTask<ItemDiscardRejection> ValidateItemAsync(
        ItemReference item, int itemId, int count, CancellationToken cancellationToken)
    {
        if (item.ItemId != itemId)
            return ItemDiscardRejection.ItemUnavailable;
        if (count > item.Count || !item.IsPile && count != 1)
            return ItemDiscardRejection.InvalidRequest;
        if (item.Snapshot.EquipmentLockId != 0)
            return ItemDiscardRejection.Locked;
        if (!item.IsPile && !item.Type.HasFlag(ItemTraits.Equipment))
            return ItemDiscardRejection.CannotDiscard;
        // A21 IRDItem::isDeletable (0x00EE7BF0, vtable+0x74) rejects [attach type] [trade delete] (enum 2).
        var definition = await attachTypes.GetAsync(item.ItemId, cancellationToken).ConfigureAwait(false);
        return definition?.AttachType == MailItemAttachType.TradeDelete
            ? ItemDiscardRejection.CannotDiscard
            : ItemDiscardRejection.None;
    }
}
