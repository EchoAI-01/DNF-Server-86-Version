using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;
using DomainResult = Dfo.Server.Data.Inventory.LimitedCubeResult;

namespace Dfo.Server.Application.Inventory;

internal sealed class LimitedCubeDomainService(
    ISelectedSessionDomainService sessions,
    IBusinessInventorySlotDomainService slots,
    IItemPlacementRuleService placements,
    IItemSlotRuleService slotRules,
    IItemLifecycleDomainService lifecycle,
    IMaterialConsumptionDomainService materials,
    IAccountMaterialRuleService accounts,
    ILimitedCubeRuleService cubeRules,
    IOpeningEffectPlanRuleService openingPlans,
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
        // Only one target piece is replaced. A stack larger than one is refused before any debit.
        if (cube is not { IsPile: true, Count: > 0 } || target is not { Count: 1 }
            || target.ItemId != expectedTargetItemId)
            return new(LimitedCubeRejection.ItemUnavailable);
        var now = clock.GetUtcNow();
        if (cube.Snapshot.EquipmentLockId != 0 || cube.Snapshot.SortLockFlag != 0
            || target.Snapshot.EquipmentLockId != 0 || target.Snapshot.SortLockFlag != 0
            || cube.Snapshot.Lifetime.IsExpired(now) || target.Snapshot.Lifetime.IsExpired(now))
            return new(LimitedCubeRejection.ItemUnavailable);

        var definition = await cubeRules.DefinitionAsync(cube.ItemId, cancellationToken).ConfigureAwait(false);
        if (definition is null || !cubeRules.AllowsTarget(definition, target.ItemId))
            return new(LimitedCubeRejection.UnsupportedContent);
        var result = cubeRules.Draw(definition, Random.Shared.NextInt64());
        if (result is null) return new(LimitedCubeRejection.UnsupportedContent);
        // Resolve the outcome before any debit: a declared result without a placement definition must
        // refuse without consuming the cube or its materials.
        var placement = await placements.PlacementForAsync(result.ItemId, cancellationToken).ConfigureAwait(false);
        var destination = await placements.PlacementForAsync(result.ItemId, targetSlot.Space, cancellationToken)
            .ConfigureAwait(false);
        if (placement is null || destination is null || !slotRules.CanOccupySlot(targetSlot, destination))
            return new(LimitedCubeRejection.UnsupportedContent);
        var replaced = target.Snapshot with
        {
            ItemId = result.ItemId,
            Count = result.Count,
            ItemUid = null,
            IsPile = placement.WorldClass == ItemWorldClass.Interchangeable,
            Type = placement.Traits,
            LegacyKind = placement.ItemKind,
            InstanceValue = placement.WorldClass == ItemWorldClass.Equipment ? target.Snapshot.InstanceValue : 0,
            AvatarDetail = null,
            CreatureDetail = null,
        };
        ItemSnapshot prepared;
        try { prepared = await lifecycle.PrepareNewAsync(replaced, cancellationToken).ConfigureAwait(false); }
        catch (Exception error) when (error is InvalidDataException or InvalidOperationException or ArgumentException)
        {
            return new(LimitedCubeRejection.UnsupportedContent);
        }

        var costs = new List<MaterialCost> { new(cubeSlot, cube.ItemId, 1) };
        var carriedCosts = new List<RecipeAmount>();
        foreach (var cost in definition.Costs)
        {
            if (!accounts.TryGetByItemId(cost.ItemId, out var material))
            {
                carriedCosts.Add(new(cost.ItemId, cost.Count));
                continue;
            }
            var accountSlot = accounts.CostFor(material.Kind, cost.Count);
            if (accountSlot.Slot == targetSlot) return new(LimitedCubeRejection.MaterialUnavailable);
            costs.Add(accountSlot);
        }
        if (carriedCosts.Count > 0)
        {
            RecipeEffectCosts planned;
            try
            {
                planned = openingPlans.MaterialCosts(carriedCosts, 1,
                    await HeldAsync(session, cubeSlot, targetSlot, cancellationToken).ConfigureAwait(false), clock.GetUtcNow());
            }
            catch (OpeningRejectedException) { return new(LimitedCubeRejection.MaterialUnavailable); }
            costs.AddRange(planned.Items.Select(item => new MaterialCost(item.Slot, item.ItemId, item.Count)));
        }

        // Combine duplicate item costs so one pile is debited once.
        costs = costs.GroupBy(cost => (cost.Slot, cost.ItemId))
            .Select(group => new MaterialCost(group.Key.Slot, group.Key.ItemId, group.Sum(cost => cost.Count)))
            .ToList();
        if (costs.Any(cost => cost.Slot == targetSlot))
            return new(LimitedCubeRejection.MaterialUnavailable);

        // Every refusal above happens before this debit. From here a failure throws, so the
        // command's work unit rolls the debit and the target replacement back together.
        var debit = await materials.ConsumeAsync(session, costs, cancellationToken).ConfigureAwait(false);
        if (!debit.Success) return new(LimitedCubeRejection.MaterialUnavailable);

        var taken = await targetBound.Container.TakeAsync(target, null, cancellationToken).ConfigureAwait(false);
        await lifecycle.DeleteItemAsync(taken, cancellationToken).ConfigureAwait(false);
        var created = await lifecycle.CreateAsync(prepared, cancellationToken).ConfigureAwait(false);
        await targetBound.Container.PutAsync(targetSlot.Index, created, cancellationToken).ConfigureAwait(false);
        var remaining = (await cubeBound.Container.GetAsync(cubeSlot.Index, cancellationToken).ConfigureAwait(false))?.Snapshot;
        var changed = costs.Select(cost => cost.Slot).Append(cubeSlot).Append(targetSlot).Distinct().ToArray();
        return new(LimitedCubeRejection.None,
            new(session, cubeSlot, targetSlot, cube.ItemId, result.ItemId, remaining, created.Snapshot, changed,
                clock.GetUtcNow()));
    }

    private async ValueTask<IReadOnlyList<OpeningHeldItem>> HeldAsync(SelectedSessionIdentity session,
        BusinessSlot cubeSlot, BusinessSlot targetSlot, CancellationToken cancellationToken)
    {
        var held = new List<OpeningHeldItem>();
        foreach (var space in Carried)
        {
            var bound = slots.Find(session.CharacterId, new BusinessSlot(space, 0));
            if (bound is null) continue;
            foreach (var item in await bound.Container.GetAllAsync(cancellationToken).ConfigureAwait(false))
            {
                var slot = new BusinessSlot(space, item.SlotIndex);
                if (slot == targetSlot || slot == cubeSlot) continue;
                held.Add(new(slot, item));
            }
        }
        return held;
    }

}
