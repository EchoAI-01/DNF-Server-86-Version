using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.UsageQuotas;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Inventory;

internal sealed class LostLandEntryItemDomainService(StackableActionRuleService actions,
    IItemUseEffectRuleService uses, ICharacterItemUseDomainService itemUse, IOpeningInventoryDomainService inventory,
    ILostLandDungeonDomainService lostLand, LostLandRuntimePolicy policy, IUsageQuotaDomainService quotas,
    IEventService events) : ILostLandEntryItemDomainService
{
    public async ValueTask<OpeningInventoryReceipt> UseAsync(SelectedSessionIdentity session, BusinessSlot slot, bool restore,
        DateTimeOffset at, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var item = await inventory.SourceAsync(session, slot, at, ct).ConfigureAwait(false);
        var expected = restore ? "[init dimension dungeon count]" : "[add enter limit dungeonincount]";
        if ((restore ? item.ItemId != 10092903 : item.ItemId is not (10093452 or 10147358))
            || await actions.MatchAsync(item.ItemId, expected, ct).ConfigureAwait(false) is not
                { ActionOperands: [1, 4000] } definition
            || await uses.RuleForAsync(item.ItemId, ct).ConfigureAwait(false) is not
                { IsReadable: true, IsConsumedOnUse: true } rule || rule.Action != expected)
            throw new OpeningRejectedException(OpeningRejection.WrongItem, "Not a Lost Land entry item.");

        var character = session.CharacterId;
        var facts = await itemUse.FactsAsync(character, uses.CooldownFor(item.ItemId, rule), at, ct).ConfigureAwait(false);
        var plan = uses.Build(rule, slot, item, facts, null, at);
        if (policy.UnlimitedEntriesForTesting || plan.Status != ItemUsability.Allowed
            || facts!.Level < definition.MinimumLevel || facts.Level > definition.MaximumLevel
            || definition.ExpiresAtUnixSeconds > 0 && definition.ExpiresAtUnixSeconds <= at.ToUnixTimeSeconds()
            || plan.Effects.OfType<ConsumeFromContainerEffect>()
                .Count(x => x.Slot == slot && x.ExpectedItemId == item.ItemId && x.Count == 1) != 1)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Lost Land entry item unavailable.");

        var quota = await lostLand.ReadQuotaAtAsync(character, at, ct).ConfigureAwait(false);
        if (quota.Remaining >= byte.MaxValue || restore && quota.Used == 0)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "No Lost Land entry can be credited.");
        if (restore)
        {
            // Restore exactly one spent entry, keeping fatigue and ticket allowances intact.
            await events.DirectAsync(new LostLandEntryRecorded(character, quota.Period, new(quota.Used, null),
                quota.Used - 1), ct).ConfigureAwait(false);
        }
        else
        {
            var bonus = await quotas.ReadAsync(character, UsageQuotaKey.LostLandBonus(quota.Period), ct).ConfigureAwait(false);
            await events.DirectAsync(new LostLandTicketUsed(character, quota.Period, bonus), ct).ConfigureAwait(false);
        }
        return (await inventory.ApplyAsync(session, plan.Effects, at, footprint, ct).ConfigureAwait(false)).Inventory;
    }
}
