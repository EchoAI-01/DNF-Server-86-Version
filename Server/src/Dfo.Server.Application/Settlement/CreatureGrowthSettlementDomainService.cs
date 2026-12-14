using Dfo.Server.Application.Inventory;
using System.Collections.Immutable;
using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Application.Creatures;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Settlement;

internal sealed class CreatureGrowthSettlementDomainService(IOpeningInventoryDomainService inventory,
    StackableActionRuleService actions, CreatureGrowthRuleService growth, ICreatureDomainService creatures,
    ICharacterActivityAdmission admission, ICharacterItemUseDomainService itemUse) : ICreatureGrowthSettlementDomainService
{
    public async ValueTask<CreatureGrowthResult> UseAsync(SelectedSessionIdentity session, BusinessSlot source,
        int petSlot, int choice, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        if (petSlot is < 0 or > 139 || source.Space is not (BusinessInventorySpace.Consumable or BusinessInventorySpace.QuickSlot)
            || admission.Conflict(ActivityAdmission.TownItemAction, session) is not null
            || await itemUse.FactsAsync(session.CharacterId, null, now, ct).ConfigureAwait(false)
                is not { Place: ItemUsePlace.Village or ItemUsePlace.SeriaRoom })
            throw Reject("Invalid creature growth location.");

        var material = await inventory.SourceAsync(session, source, now, ct).ConfigureAwait(false);
        if (material.Snapshot is { IsMirror: true } or { EquipmentLockId: not 0 } or { SortLockFlag: not 0 }
            || await actions.MatchAsync(material.ItemId, "[creature growth]", ct).ConfigureAwait(false) is not
                { ActionOperands: [_, 1, _, ..] } action
            || action.ExpiresAtUnixSeconds != 0 && now.ToUnixTimeSeconds() >= action.ExpiresAtUnixSeconds)
            throw Reject("Expected a group 1 creature growth material.");

        var store = creatures.GetStore(session.CharacterId);
        var bag = store.FindContainer(BusinessInventorySpace.CreatureInventory) ?? throw Reject("No pet bag.");
        var item = await bag.GetAsync(petSlot, ct).ConfigureAwait(false);
        if (item?.ItemUid is not { } uid || item.Snapshot is not
            { Type: ItemTraits.Creature, LegacyKind: 5, IsPile: false, IsMirror: false, SealFlag: 0, EquipmentLockId: 0, SortLockFlag: 0 }
            || item.Snapshot.Lifetime.IsExpired(now) || item.Snapshot.CreatureDetail is null)
            throw Reject("Expected a live unlocked pet.");

        var (cost, target) = growth.Resolve(action, material.ItemId, material.Count, item.ItemId, choice, Random.Shared.Next());
        var pet = await creatures.Of(session.CharacterId).FindPetAsync(uid.Value, ct).ConfigureAwait(false)
            ?? throw Reject("Unknown pet.");
        var change = await pet.GrowAsync(item.ItemId, target, ct).ConfigureAwait(false);
        if (change is null || change.Slot.Index != petSlot)
            throw Reject("Invalid growth target or stale pet slot.");

        footprint.RecordInventorySlots(session, [change.Slot]);
        var result = await inventory.ApplyAsync(session,
            [new ConsumeFromContainerEffect(source, material.ItemId, cost)], now, footprint, ct).ConfigureAwait(false);
        var pets = await store.ReadAllAsync(ct).ConfigureAwait(false);
        if (pets.Count > byte.MaxValue) throw Reject("Creature list exceeds the wire count.");
        var receipt = result.Inventory with
        {
            Updates = result.Inventory.Updates.Add(new(change.Slot, change.Core.ItemUid, change.Core)),
            Replaced = target == item.ItemId ? result.Inventory.Replaced : result.Inventory.Replaced.Add(change.Slot),
            CreaturesChanged = true,
            Pets = pets.Select(CreatureRuntimeProjection.Build).ToImmutableArray(),
        };
        return new(receipt, cost, item.ItemId, target);
    }

    private static OpeningRejectedException Reject(string detail) => new(OpeningRejection.ItemUnusable, detail);
}

internal sealed class CreatureGrowthRuleService(ICreatureGrowthSource growth)
{
    public (int Cost, int Target) Resolve(StackableActionDefinition action, int material, int count, int pet, int choice, int seed)
    {
        // A B-model occurs in both fixed and weighted rows. The material declares their priority.
        var rule = action.ActionOperands.Skip(2)
            .Select(type => growth.Find(action.ActionOperands[1], material, pet, (CreatureGrowthKind)type))
            .FirstOrDefault(row => row is not null);
        if (rule is null || count < rule.Cost)
            throw Reject("No matching recipe or insufficient material.");
        return (rule.Cost, SelectTarget(rule, pet, choice, new Random(seed).Next));
    }

    internal static int SelectTarget(CreatureGrowthRule rule, int current, int choice, Func<int, int> next)
    {
        if (rule.Kind is CreatureGrowthKind.SelectAttribute or CreatureGrowthKind.ChangeAttribute)
            return choice >= 1 && choice <= rule.Targets.Length ? rule.Targets[choice - 1] : throw Reject("Invalid attribute choice.");
        if (choice != 0) throw Reject("Unexpected attribute choice.");
        if (rule.Kind == CreatureGrowthKind.Fixed) return rule.Targets[0];
        if (current == rule.Targets[^1]) throw Reject("Creature is already at its maximum stage.");
        var roll = next(10000);
        for (var index = 0; index < rule.Weights.Length; index++)
        {
            roll -= rule.Weights[index];
            if (roll < 0) return rule.Targets[index];
        }
        throw Reject("Invalid creature growth weights.");
    }

    private static OpeningRejectedException Reject(string detail) => new(OpeningRejection.ItemUnusable, detail);
}
