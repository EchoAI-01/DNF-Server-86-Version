using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;
using ContentResult = Dfo.Server.Abstractions.Content.LimitedCubeResult;
using DomainResult = Dfo.Server.Data.Inventory.LimitedCubeResult;

namespace Dfo.Server.Application.Inventory;

internal sealed class LimitedCubeDomainService(
    ISelectedSessionDomainService sessions,
    IBusinessInventorySlotDomainService slots,
    IItemPlacementRuleService placements,
    IItemLifecycleDomainService lifecycle,
    IMaterialConsumptionDomainService materials,
    IAccountMaterialRuleService accounts,
    ILimitedCubeDefinitionSource definitions,
    TimeProvider clock) : ILimitedCubeDomainService
{
    private static readonly BusinessInventorySpace[] Carried =
    [
        BusinessInventorySpace.CarriedEquipment, BusinessInventorySpace.Consumable,
        BusinessInventorySpace.Material, BusinessInventorySpace.Quest,
        BusinessInventorySpace.ExpertMaterial,
    ];

    public async ValueTask<DomainResult> UseAsync(SelectedSessionIdentity session, BusinessSlot cubeSlot,
        BusinessSlot targetSlot, int expectedTargetItemId, IEffectFootprintRecorder footprint,
        CancellationToken cancellationToken)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        if (!sessions.IsInWorld(session)) return new(LimitedCubeRejection.NoSession);
        if (cubeSlot == targetSlot || expectedTargetItemId <= 0
            || !Carried.Contains(cubeSlot.Space) || !Carried.Contains(targetSlot.Space))
            return new(LimitedCubeRejection.InvalidRequest);
        var cubeBound = slots.Find(session.CharacterId, cubeSlot);
        var targetBound = slots.Find(session.CharacterId, targetSlot);
        if (cubeBound is null || targetBound is null)
            return new(LimitedCubeRejection.ItemUnavailable);
        var cube = await cubeBound.Container.GetAsync(cubeBound.Slot.Index, cancellationToken).ConfigureAwait(false);
        var target = await targetBound.Container.GetAsync(targetBound.Slot.Index, cancellationToken).ConfigureAwait(false);
        if (cube is not { IsPile: true, Count: > 0 } || target is not { Count: 1 }
            || target.ItemId != expectedTargetItemId)
            return new(LimitedCubeRejection.ItemUnavailable);
        if (cube.Snapshot.EquipmentLockId != 0 || cube.Snapshot.SortLockFlag != 0
            || target.Snapshot.EquipmentLockId != 0 || target.Snapshot.SortLockFlag != 0)
            return new(LimitedCubeRejection.ItemUnavailable);

        var definition = await definitions.FindAsync(cube.ItemId, cancellationToken).ConfigureAwait(false);
        if (definition is null || !definition.TargetItemIds.Contains(target.ItemId)
            || definition.Results.Count == 0)
            return new(LimitedCubeRejection.UnsupportedContent);

        var costs = new List<MaterialCost> { new(cubeSlot, cube.ItemId, 1) };
        foreach (var cost in definition.Costs)
        {
            if (!accounts.TryGetByItemId(cost.ItemId, out var material))
            {
                var found = await FindCarriedCostAsync(session, cost, targetSlot, cancellationToken).ConfigureAwait(false);
                if (found is null) return new(LimitedCubeRejection.MaterialUnavailable);
                costs.Add(found);
                continue;
            }
            var accountSlot = accounts.CostFor(material.Kind, cost.Count);
            if (accountSlot.Slot == targetSlot) return new(LimitedCubeRejection.MaterialUnavailable);
            costs.Add(accountSlot);
        }

        // Combine duplicate item costs so one pile is debited once.
        costs = costs.GroupBy(cost => (cost.Slot, cost.ItemId))
            .Select(group => new MaterialCost(group.Key.Slot, group.Key.ItemId, group.Sum(cost => cost.Count)))
            .ToList();
        if (costs.Any(cost => cost.Slot == targetSlot))
            return new(LimitedCubeRejection.MaterialUnavailable);

        var debit = await materials.ConsumeAsync(session, costs, cancellationToken).ConfigureAwait(false);
        if (!debit.Success) return new(LimitedCubeRejection.MaterialUnavailable);

        var result = Pick(definition.Results);
        var placement = await placements.PlacementForAsync(result.ItemId, cancellationToken).ConfigureAwait(false);
        if (placement is null) return new(LimitedCubeRejection.UnsupportedContent);
        var old = target.Snapshot;
        var replaced = old with
        {
            ItemId = result.ItemId,
            Count = result.Count,
            ItemUid = null,
            IsPile = placement.WorldClass == ItemWorldClass.Interchangeable,
            Type = placement.Traits,
            LegacyKind = placement.ItemKind,
            InstanceValue = placement.WorldClass == ItemWorldClass.Equipment ? old.InstanceValue : 0,
            AvatarDetail = null,
            CreatureDetail = null,
        };
        var taken = await targetBound.Container.TakeAsync(target, null, cancellationToken).ConfigureAwait(false);
        await lifecycle.DeleteItemAsync(taken, cancellationToken).ConfigureAwait(false);
        var created = await lifecycle.CreateAsync(replaced, cancellationToken).ConfigureAwait(false);
        await targetBound.Container.PutAsync(targetSlot.Index, created, cancellationToken).ConfigureAwait(false);
        var remaining = (await cubeBound.Container.GetAsync(cubeSlot.Index, cancellationToken).ConfigureAwait(false))?.Snapshot;
        var changed = costs.Select(cost => cost.Slot).Append(cubeSlot).Append(targetSlot).Distinct().ToArray();
        return new(LimitedCubeRejection.None,
            new(session, cubeSlot, targetSlot, cube.ItemId, result.ItemId, remaining, created.Snapshot, changed,
                clock.GetUtcNow()));
    }

    private async ValueTask<MaterialCost?> FindCarriedCostAsync(SelectedSessionIdentity session,
        LimitedCubeCost cost, BusinessSlot targetSlot, CancellationToken cancellationToken)
    {
        foreach (var space in Carried)
        {
            for (var index = 0; index < 56; index++)
            {
                var slot = new BusinessSlot(space, index);
                if (slot == targetSlot) continue;
                var bound = slots.Find(session.CharacterId, slot);
                if (bound is null) continue;
                var item = await bound.Container.GetAsync(bound.Slot.Index, cancellationToken).ConfigureAwait(false);
                if (item is not { IsPile: true } || item.ItemId != cost.ItemId || item.Count < cost.Count) continue;
                return new(slot, cost.ItemId, cost.Count);
            }
        }
        return null;
    }

    private static ContentResult Pick(IReadOnlyList<ContentResult> results)
    {
        var total = results.Sum(result => (long)result.Weight);
        var roll = (int)(Random.Shared.NextInt64(total));
        foreach (var result in results)
        {
            if (roll < result.Weight) return result;
            roll -= result.Weight;
        }
        return results[^1];
    }
}
