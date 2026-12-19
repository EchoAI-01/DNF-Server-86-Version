using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class EquipmentEnchantDomainService(
    ISelectedSessionDomainService sessions,
    IBusinessInventorySlotDomainService slots,
    IEquipmentDomainService equipments,
    ICreatureInstanceDomainService creatures,
    IEquipmentEffectPlanRuleService rules,
    IEquipmentEnchantRollSource rolls,
    IApplyEffectsDomainService effects,
    IInventoryEffectPreflightDomainService preflight,
    TimeProvider clock) : IEquipmentEnchantDomainService
{
    public async ValueTask<EquipmentEnchantResult> EnchantAsync(
        SelectedSessionIdentity session, BusinessSlot beadSlot, BusinessSlot targetSlot,
        IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        if (!sessions.IsInWorld(session))
            return new(EquipmentEnchantRejection.NoSession);

        var isPetTarget = targetSlot.Space is BusinessInventorySpace.CreatureInventory or BusinessInventorySpace.WornCreature;
        var isEquipmentTarget = targetSlot.Space == BusinessInventorySpace.CarriedEquipment
            || targetSlot.Space.IsWornEquipmentSpace();
        if (!beadSlot.Space.IsCarriedItemSpace()
            || !(isEquipmentTarget || isPetTarget)
            || beadSlot == targetSlot)
            return new(EquipmentEnchantRejection.InvalidRequest);

        BoundInventorySlot? beadBound;
        BoundInventorySlot? targetBound;
        try
        {
            beadBound = slots.Find(session.CharacterId, beadSlot);
            targetBound = slots.Find(session.CharacterId, targetSlot);
        }
        catch (InventorySlotMappingException)
        {
            return new(EquipmentEnchantRejection.InvalidRequest);
        }
        if (beadBound is null || targetBound is null)
            return new(EquipmentEnchantRejection.ItemUnavailable);
        var bead = await beadBound.Container.GetAsync(beadBound.Slot.Index, ct)
            .ConfigureAwait(false);
        ItemReference? target = null;
        if (isPetTarget)
        {
            var candidate = await targetBound.Container.GetAsync(targetBound.Slot.Index, ct).ConfigureAwait(false);
            if (candidate is { IsPile: false, ItemUid: { } petUid } && candidate.Type.HasFlag(ItemTraits.Creature))
            {
                var pet = await creatures.Of(session.CharacterId).FindPetAsync(petUid.Value, ct).ConfigureAwait(false);
                if (pet is not null)
                {
                    _ = await pet.ReadAsync(ct).ConfigureAwait(false);
                    target = candidate;
                }
            }
        }
        else
        {
            var instance = await equipments.Of(session.CharacterId).FindAtAsync(targetSlot, ct).ConfigureAwait(false);
            target = instance is null ? null : await instance.ReadAsync(ct).ConfigureAwait(false);
        }
        if (target is null)
            return new(EquipmentEnchantRejection.ItemUnavailable);
        if (target.Snapshot.Lifetime.IsExpired(clock.GetUtcNow()))
            return new(EquipmentEnchantRejection.ItemUnavailable);
        if (target.Snapshot.EquipmentLockId != 0 || target.Snapshot.SortLockFlag != 0)
            return new(EquipmentEnchantRejection.Locked);
        if (bead is not { IsPile: true, Count: > 0 })
            return new(EquipmentEnchantRejection.MaterialUnavailable);
        if (bead.Snapshot.EquipmentLockId != 0 || bead.Snapshot.SortLockFlag != 0
            || bead.Snapshot.Lifetime.IsExpired(clock.GetUtcNow()))
            return new(EquipmentEnchantRejection.MaterialUnavailable);
        var plan = await rules.EnchantAsync(target, beadSlot, bead.Snapshot, rolls.Next, ct, isPetTarget).ConfigureAwait(false);
        var cardId = plan.Decision;
        if (cardId is null) return new(EquipmentEnchantRejection.UnsupportedContent);

        var context = new EffectExecutionContext(session.AccountId, session.CharacterId, clock.GetUtcNow(), footprint, session);
        if ((await preflight.PreviewAsync(context, plan.Effects, ct).ConfigureAwait(false)).Rejection != InventoryEffectRejection.None)
            return new(EquipmentEnchantRejection.MaterialUnavailable);
        var applied = await effects.ApplyAsync(context, plan.Effects, ct).ConfigureAwait(false);
        var changed = isPetTarget
            ? applied.Changes<PetEnchantmentEffectChange>().Single().After
            : applied.Changes<EquipmentEffectChange>().Single().After!;
        var remaining = (await beadBound.Container.GetAsync(beadSlot.Index, ct).ConfigureAwait(false))?.Snapshot;
        return new(EquipmentEnchantRejection.None,
            new(session, beadSlot, targetSlot, cardId.Value, changed,
                remaining, context.At));
    }
}
