using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Execution;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Creatures;

/// <summary>Seals an unequipped creature into its PVF-declared tradable capsule atomically.</summary>
internal sealed class CreatureSealDomainService(
    ISelectedSessionDomainService sessions,
    ICharacterActivityAdmission activityAdmission,
    ICharacterBusinessInventoryDomainService inventories,
    ICreatureDomainService creatures,
    ICreatureRuntimeDomainService creatureRuntime,
    IItemLifecycleDomainService lifecycle,
    IItemDomainStore itemStore,
    IDomainTransactionAccessor transactions,
    ICreatureSealRuleService rules,
    TimeProvider clock) : ICreatureSealDomainService
{
    public async ValueTask<CreatureSealOutcome> SealAsync(
        SelectedSessionIdentity session,
        BusinessSlot toolSlot,
        BusinessSlot creatureSlot,
        int expectedCreatureItemId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        GameplayWriteAssertion.Writing(nameof(CreatureSealDomainService) + "." + nameof(SealAsync));

        var tx = transactions.Current
            ?? throw new InvalidOperationException("Creature sealing requires a domain transaction.");
        if (!sessions.IsInWorld(session))
            return new(CreatureSealRejection.NoSession);
        if (activityAdmission.Conflict(ActivityAdmission.TownItemAction, session) is not null)
            return new(CreatureSealRejection.InvalidRequest);

        if (toolSlot.Space is not (BusinessInventorySpace.Consumable or BusinessInventorySpace.QuickSlot)
            || toolSlot.Index < 0)
            return new(CreatureSealRejection.InvalidTool);
        if (creatureSlot.Space == BusinessInventorySpace.WornCreature)
            return new(CreatureSealRejection.EquippedCreature);
        if (creatureSlot.Space != BusinessInventorySpace.CreatureInventory || creatureSlot.Index < 0)
            return new(CreatureSealRejection.InvalidCreature);

        var itemInventory = inventories.GetStore(session.CharacterId, BusinessInventoryStoreKind.Item);
        var toolContainer = itemInventory.FindContainer(toolSlot.Space);
        var consumableContainer = itemInventory.FindContainer(BusinessInventorySpace.Consumable);
        var creatureStore = creatures.GetStore(session.CharacterId);
        var creatureContainer = creatureStore.FindContainer(BusinessInventorySpace.CreatureInventory);
        if (toolContainer is null || consumableContainer is null || creatureContainer is null)
            return new(CreatureSealRejection.NoSession);

        var toolRef = await toolContainer.GetAsync(toolSlot.Index, cancellationToken).ConfigureAwait(false);
        if (toolRef is null)
            return new(CreatureSealRejection.InvalidTool);

        var creatureRef = await creatureContainer.GetAsync(creatureSlot.Index, cancellationToken).ConfigureAwait(false);
        if (creatureRef is null)
            return new(CreatureSealRejection.InvalidCreature);
        if (expectedCreatureItemId > 0 && creatureRef.ItemId != expectedCreatureItemId)
            return new(CreatureSealRejection.InvalidCreature);

        var currentEquipped = await creatureStore.CurrentAsync(cancellationToken).ConfigureAwait(false);
        if (currentEquipped is not null && creatureRef.ItemUid is { } uid && currentEquipped.ItemUid == uid.Value)
            return new(CreatureSealRejection.EquippedCreature);

        var now = clock.GetUtcNow();
        var decision = await rules.EvaluateAsync(toolRef.Snapshot, creatureRef.Snapshot, creatureSlot, now, cancellationToken)
            .ConfigureAwait(false);
        if (!decision.Allowed)
            return new(decision.Rejection);

        var plan = decision.Plan!;
        var openSlots = await consumableContainer.OpenSlotCountAsync(cancellationToken).ConfigureAwait(false);
        var limited = InventoryCapacityPlacement.Limit(plan.CapsulePlacement, openSlots);
        if (limited is null)
            return new(CreatureSealRejection.NoSpace);

        var occupied = (await consumableContainer.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .Select(item => item.SlotIndex)
            .ToHashSet();
        var capsuleIndex = FindDestinationSlot(limited, occupied, toolSlot, toolRef.Count);
        if (capsuleIndex is null)
            return new(CreatureSealRejection.NoSpace);

        var capsuleSlot = new BusinessSlot(BusinessInventorySpace.Consumable, capsuleIndex.Value);

        // Execute atomic mutation: consume 1 tool, remove target creature, create & place capsule.
        var takenTool = await toolContainer.TakeAsync(toolRef, 1, cancellationToken).ConfigureAwait(false);
        await lifecycle.DeleteItemAsync(takenTool, cancellationToken).ConfigureAwait(false);

        var takenCreature = await creatureContainer.TakeAsync(creatureRef, null, cancellationToken).ConfigureAwait(false);
        await lifecycle.DeleteItemAsync(takenCreature, cancellationToken).ConfigureAwait(false);

        var capsuleRecord = await lifecycle.CreateAsync(new ItemSnapshot
        {
            ItemId = plan.CapsuleItemId,
            Count = 1,
            IsPile = true,
            Type = plan.CapsulePlacement.Traits,
            LegacyKind = plan.CapsulePlacement.ItemKind,
            Attribute = plan.CapsuleAttribute,
            Marker16 = -1,
            RandomOptionChangedIndex = byte.MaxValue,
        }, cancellationToken).ConfigureAwait(false);
        await consumableContainer.PutAsync(capsuleIndex.Value, capsuleRecord, cancellationToken).ConfigureAwait(false);

        await itemStore.SessionIn(tx).ApplyDecidedWritesAsync(cancellationToken).ConfigureAwait(false);
        creatureRuntime.Invalidate(session.CharacterId);

        var toolAfterRef = toolSlot == capsuleSlot
            ? null
            : await toolContainer.GetAsync(toolSlot.Index, cancellationToken).ConfigureAwait(false);
        var remainingTools = toolAfterRef is not null && toolAfterRef.ItemId == toolRef.ItemId ? toolAfterRef.Count : 0;
        var toolAfter = remainingTools > 0 ? toolAfterRef!.Snapshot : null;
        var capsuleAfterRef = await consumableContainer.GetAsync(capsuleIndex.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Sealed creature capsule is absent after commit.");
        var petStates = await creatureStore.ReadAllAsync(cancellationToken).ConfigureAwait(false);
        var pets = petStates.Select(CreatureRuntimeProjection.Build).ToArray();

        return new(CreatureSealRejection.None, new(
            session,
            toolSlot,
            creatureSlot,
            capsuleSlot,
            toolRef.ItemId,
            remainingTools,
            creatureRef.ItemId,
            plan.CapsuleItemId,
            toolAfter,
            capsuleAfterRef.Snapshot,
            pets,
            now));
    }

    private static int? FindDestinationSlot(
        ItemPlacement limited,
        HashSet<int> occupied,
        BusinessSlot toolSlot,
        int toolCount)
    {
        for (var index = limited.Destination.FirstIndex; index <= limited.Destination.LastIndex; index++)
        {
            if (!occupied.Contains(index))
                return index;
        }

        // Consuming the final tool frees its own Consumable slot for the produced capsule.
        if (toolCount == 1
            && toolSlot.Space == BusinessInventorySpace.Consumable
            && toolSlot.Index >= limited.Destination.FirstIndex
            && toolSlot.Index <= limited.Destination.LastIndex)
        {
            return toolSlot.Index;
        }

        return null;
    }
}
