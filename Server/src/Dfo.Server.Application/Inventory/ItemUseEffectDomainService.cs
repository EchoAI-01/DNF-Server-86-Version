using Dfo.Server.Abstractions.World;
using Dfo.Server.Abstractions.Activities;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Guilds;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Pvp;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Inventory;

internal sealed class ItemUseEffectDomainService(ICharacterItemUseDomainService itemUse,
    IItemUseEffectRuleService rules, IApplyEffectsDomainService effects,
    ICreatureInstanceDomainService creatures, TimeProvider clock,
    Dfo.Server.Abstractions.DomainEvents.IEventService events,
    IExperienceItemDomainService experienceItems, IEntryAllowanceItemDomainService entryItems,
    ICharacterActivityAdmission activityAdmission, IReviveCoinDomainService reviveCoins,
    Dfo.Server.Abstractions.Rental.IAccountLuckyStarDomainService luckyStars,
    IOpeningInventoryDomainService openingInventory,
    IGuildDungeonDomainService guildDungeons, ITimedItemEffectTable itemEffects,
    ITownDisguiseDomainService disguises, StackableUseParticipants participants,
    IDungeonRunQueryDomainService runs, IConsumableStateDomainService usages,
    IPotionBuffDomainService potions, IStreetAssaultProtectionDomainService protection,
    IMaterialConsumptionDomainService materials, ILogger<ItemUseEffectDomainService> logger) : IItemUseEffectDomainService
{
    private enum UsePath { Ordinary, SharedEffect, LuckyStarAction, GuildExtensionAction, TransformationAction }

    public CharacterActivity? StackableUseConflict(SelectedSessionIdentity session) =>
        activityAdmission.Conflict(ActivityAdmission.StackableItemUse, session);

    public async ValueTask<ItemUseApplication> UseAsync(SelectedSessionIdentity session, BusinessSlot source,
        ItemReference item, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandActive(session);
        if (participants.OwnerOf(item.ItemId) is { } owner)
            return await owner.UseAsync(session, source, item, footprint, ct).ConfigureAwait(false);
        if (await reviveCoins.TryUseAsync(session, source, item, footprint, ct).ConfigureAwait(false) is { } coin)
            return coin;
        footprint.DemandActive(session);
        if (await entryItems.TryUseAsync(session, source, item, footprint, ct).ConfigureAwait(false) is { } allowance)
            return allowance;
        footprint.DemandActive(session);
        if (await experienceItems.TryUseAsync(session, source, item, footprint, ct).ConfigureAwait(false) is { } experience)
        {
            if (experience.Status == ItemUsability.Allowed)
            {
                footprint.DemandActive(session);
                await events.EnqueueAsync(new Dfo.Server.Abstractions.Achievements.ItemUsed(
                    session.CharacterId, item.ItemId, 1), ct).ConfigureAwait(false);
            }
            return experience;
        }

        if (await rules.OrdinaryUseRuleAsync(item.ItemId, ct).ConfigureAwait(false) is not { } rule)
            return new(ItemUsability.NotAUsableItem, item.ItemId, item.Count);
        return await UseWithRuleAsync(session, source, item, rule, clock.GetUtcNow(), footprint,
            UsePath.Ordinary, ct).ConfigureAwait(false);
    }

    public async ValueTask<(ItemUseApplication Use, byte Selector)?> UseSharedEffectAsync(SelectedSessionIdentity session,
        BusinessSlot source, ItemReference item, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandActive(session);
        if (await rules.RuleForAsync(item.ItemId, ct).ConfigureAwait(false) is not
            { IsReadable: true, IsConsumedOnUse: true, SharedEffectSelector: { } selector } rule)
            return null;
        var use = await UseWithRuleAsync(session, source, item, rule, clock.GetUtcNow(), footprint,
            UsePath.SharedEffect, ct).ConfigureAwait(false);
        return (use, selector);
    }

    public async ValueTask<TransformationReceipt> UseTransformationAsync(SelectedSessionIdentity session, BusinessSlot source, TransformationKind kind,
        DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandActive(session);
        var item = await openingInventory.SourceAsync(session, source, at, ct).ConfigureAwait(false);
        var rule = kind switch
        {
            TransformationKind.DungeonRidable => await rules.RidableActionRuleAsync(item.ItemId, ct).ConfigureAwait(false),
            TransformationKind.TownMonster => await rules.TownMonsterActionRuleAsync(item.ItemId, ct).ConfigureAwait(false),
            _ => null,
        };
        if (rule is null)
            throw new OpeningRejectedException(OpeningRejection.WrongItem, "Expected a matching transformation capsule.");
        var use = await UseWithRuleAsync(session, source, item, rule, at, footprint, UsePath.TransformationAction, ct)
            .ConfigureAwait(false);
        return new(use.OpeningReceipt
            ?? throw new OpeningRejectedException(OpeningRejection.ItemUnusable, $"Transformation refused: {use.Status}."),
            use.Outcome as OneMatchBuffOutcome);
    }

    public async ValueTask<OpeningInventoryReceipt> UseLuckyStarActionAsync(SelectedSessionIdentity session, BusinessSlot source,
        DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var item = await openingInventory.SourceAsync(session, source, at, ct).ConfigureAwait(false);
        var rule = await rules.LuckyStarActionRuleAsync(item.ItemId, ct).ConfigureAwait(false)
            ?? throw new OpeningRejectedException(OpeningRejection.WrongItem, $"Item {item.ItemId} is not a supported lucky star action item.");
        var use = await UseWithRuleAsync(session, source, item, rule, at, footprint,
            UsePath.LuckyStarAction, ct).ConfigureAwait(false);
        return use.OpeningReceipt
            ?? throw new OpeningRejectedException(OpeningRejection.ItemUnusable, $"Lucky star item use refused: {use.Status}.");
    }

    public async ValueTask<OpeningInventoryReceipt> UseGuildDungeonExtensionActionAsync(SelectedSessionIdentity session,
        BusinessSlot source, DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var item = await openingInventory.SourceAsync(session, source, at, ct).ConfigureAwait(false);
        if (await rules.GuildExtensionActionRuleAsync(item.ItemId, ct).ConfigureAwait(false) is not { } rule)
            throw new OpeningRejectedException(OpeningRejection.WrongItem, "The slot does not hold a guild dungeon extension ticket.");
        var use = await UseWithRuleAsync(session, source, item, rule, at, footprint, UsePath.GuildExtensionAction, ct)
            .ConfigureAwait(false);
        return use.OpeningReceipt
            ?? throw new OpeningRejectedException(OpeningRejection.ItemUnusable, $"Guild dungeon extension refused: {use.Status}.");
    }

    private async ValueTask<ItemUseApplication> UseWithRuleAsync(SelectedSessionIdentity session, BusinessSlot source,
        ItemReference item, ItemUseRule rule, DateTimeOffset at, IEffectFootprintRecorder footprint,
        UsePath path, CancellationToken ct)
    {
        // Every entry takes its session from the connection inside the same command, so it is the current one.
        if (rule.SummonsApc && activityAdmission.Conflict(ActivityAdmission.ApcSummon, session) is not null)
            return new(ItemUsability.PlaceNotAllowed, item.ItemId, item.Count);
        var facts = !rule.IsReadable ? null : await itemUse.FactsAsync(session.CharacterId,
            rules.CooldownFor(item.ItemId, rule), at, ct).ConfigureAwait(false);
        var pet = item.ItemId == 24 ? await creatures.Of(session.CharacterId).CurrentPetAsync(ct).ConfigureAwait(false) : null;
        var restrictsDungeon = rule.UsableDungeonIds.Count > 0 || rule.ProhibitedDungeonIds.Count > 0;
        var situation = new ItemUseSituation(restrictsDungeon ? runs.Find(session.CharacterId)?.Layout.DungeonId : null,
            rule.DailyLimit is null ? null : await usages.UsageAsync(session.CharacterId, item.ItemId, ct).ConfigureAwait(false));
        var plan = rules.Build(rule, source, item, facts, pet?.ItemUid, at, situation: situation, seed: Random.Shared.Next());
        if (plan.Status != ItemUsability.Allowed) return new(plan.Status, item.ItemId, item.Count);
        if (plan.Effects.Any(effect => effect is StartTownDisguiseEffect) && !disguises.CanStart(session))
            return new(ItemUsability.PlaceNotAllowed, item.ItemId, item.Count);
        if (rule.CountedPotion is { } potion && potions.HasActive(session, potion.Kind))
            return new(ItemUsability.NotAUsableItem, item.ItemId, item.Count);
        if (rule.PreventsStreetAssault)
        {
            var permission = protection.CanUsePeaceShout(session);
            if (permission != ItemUsability.Allowed) return new(permission, item.ItemId, item.Count);
        }
        if ((rule.PreventsStreetAssault || rule.ReinforcementPotion is not null) &&
            (await itemEffects.ReadActiveAsync(session.CharacterId, at, ct).ConfigureAwait(false))
                .Any(row => row.ItemId == item.ItemId))
            return new(ItemUsability.OnCooldown, item.ItemId, item.Count);
        if (path == UsePath.GuildExtensionAction)
        {
            if (await rules.GuildExtensionCostAsync(item.ItemId, source, plan, ct).ConfigureAwait(false) is not { } cost)
                return new(ItemUsability.NotAUsableItem, item.ItemId, item.Count);
            footprint.DemandActive(session);
            if (!await guildDungeons.TryExtendAsync(session.CharacterId, cost, at, ct)
                .ConfigureAwait(false))
                return new(ItemUsability.PlaceNotAllowed, item.ItemId, item.Count);
        }
        if (rule.Action == ItemUseEffectRuleService.RentPointAction)
        {
            if (plan.Effects.OfType<ConsumeFromContainerEffect>().Count(x => x.Slot == source && x.ExpectedItemId == item.ItemId && x.Count == 1) != 1)
                return new(ItemUsability.NotAUsableItem, item.ItemId, item.Count);
            footprint.DemandActive(session);
            var granted = await luckyStars.GrantFromItemAsync(session.AccountId, item.ItemId, ct).ConfigureAwait(false);
            if (!granted.Succeeded) return new(ItemUsability.CharacterStateUnavailable, item.ItemId, item.Count);
            footprint.RecordRentalState(session);
        }
        footprint.DemandActive(session);
        IReadOnlyList<MaterialDebit> debits = [];
        if (path == UsePath.Ordinary && rule.ConsumeItems.Count > 0)
        {
            footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
            var costs = rule.ConsumeItems.Select(cost =>
            {
                if (!AccountMaterialCatalog.TryGetSlotIndex(cost.ItemId, out var index))
                    throw new InvalidOperationException($"Unsupported use material {cost.ItemId}.");
                return new MaterialCost(new(BusinessInventorySpace.SharedMaterial, index), cost.ItemId, cost.Count);
            }).ToArray();
            var payment = await materials.ConsumeAsync(session, costs, ct).ConfigureAwait(false);
            footprint.DemandActive(session);
            if (!payment.Success)
            {
                // A21 has already summoned. Missing stacks and short balances still start the cooldown.
                if (payment.Rejection is not ("InvalidMaterial" or "InsufficientBalance"))
                    throw new InvalidOperationException($"Cannot settle use materials: {payment.Rejection}.");
                logger.LogWarning("Summon card {CardId} character={CharacterId} account={AccountId}: no materials spent ({Reason}); required {Costs}, starting cooldown",
                    item.ItemId, session.CharacterId.Value, session.AccountId, payment.Rejection,
                    string.Join(", ", costs.Select(cost => $"{cost.ItemId}x{cost.Count}")));
            }
            debits = payment.Debits;
            if (debits.Count > 0)
                footprint.RecordInventorySlots(session, [.. debits.Select(debit => debit.Cost.Slot)]);
        }
        var opening = path is UsePath.LuckyStarAction or UsePath.GuildExtensionAction or UsePath.TransformationAction
            ? await openingInventory.ApplyAsync(session, plan.Effects, at, footprint, ct).ConfigureAwait(false)
            : null;
        var applied = opening?.Applied ?? await effects.ApplyAsync(new(session.AccountId, session.CharacterId, at, footprint, session),
            plan.Effects, ct).ConfigureAwait(false);
        var remaining = applied.Changes<ContainerConsumptionChange>().LastOrDefault(x => x.Slot == source)?.RemainingCount ?? item.Count;
        footprint.DemandActive(session);
        await events.EnqueueAsync(new Dfo.Server.Abstractions.Achievements.ItemUsed(session.CharacterId, item.ItemId, 1), ct);
        return new(ItemUsability.Allowed, item.ItemId, remaining, applied)
        {
            OpeningReceipt = opening?.Inventory, MaterialDebits = debits,
            Outcome = applied.Changes<PotionBuffChange>().SingleOrDefault() is { } buff ? new PotionBuffOutcome(buff)
                : applied.Changes<SessionBenefitChange>().Select(change => change.Buff).SingleOrDefault(change => change is not null)
        };
    }
}
