using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Application.DomainEvents;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Inventory;

internal static class InventoryEventInterests
{
    private static readonly DomainEventKey<InventoryContentsChanged, (InventoryOwnerType?, InventoryContainerType)> Container =
        new(change => change.Container.TryGetOwner(out var owner, out var type)
            ? (owner.Scope, type) : (null, default));

    internal static readonly DomainEventInterest<InventoryContentsChanged> Materials = Container.In(
        (InventoryOwnerType.Character, InventoryContainerType.Main),
        (InventoryOwnerType.Account, InventoryContainerType.SharedMaterial));

    internal static readonly DomainEventInterest<InventoryContentsChanged> Achievements = Container.In(
        (InventoryOwnerType.Character, InventoryContainerType.Main),
        (InventoryOwnerType.Character, InventoryContainerType.SharedMaterial),
        (InventoryOwnerType.Account, InventoryContainerType.SharedMaterial),
        (InventoryOwnerType.Character, InventoryContainerType.Avatar),
        (InventoryOwnerType.Character, InventoryContainerType.Pet),
        (InventoryOwnerType.Character, InventoryContainerType.Equipment));
}
