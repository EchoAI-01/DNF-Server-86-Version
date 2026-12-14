using Dfo.Server.Application.Inventory;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Settlement;

internal sealed class DespairTowerCouponSettlementDomainService(IOpeningInventoryDomainService inventory,
    StackableActionRuleService actions, ICharacterItemUseDomainService itemUse, IItemUseRuleService uses,
    ICharacterConditionTable conditions, ISpecialConsumableEffectPlanRuleService plans,
    IConsumableStateDomainService states, IItemUsageRuleService usage, IDespairTowerDomainService tower)
    : IDespairTowerCouponSettlementDomainService
{
    public async ValueTask<DespairTowerCouponResult> UseAsync(SelectedSessionIdentity session, BusinessSlot slot,
        uint? requestedClearedFloor, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var item = await inventory.SourceAsync(session, slot, now, ct).ConfigureAwait(false);
        var expected = requestedClearedFloor.HasValue ? "[elevator tower of despair]" : "[clear layer despair dungeon]";
        if (await actions.MatchAsync(item.ItemId, expected, ct).ConfigureAwait(false) is not { } ticket
            || await uses.RuleForAsync(item.ItemId, ct).ConfigureAwait(false) is not
                { IsReadable: true, StackableType: "[waste]", IsConsumedOnUse: true } rule || rule.Action != expected)
            throw new OpeningRejectedException(OpeningRejection.WrongItem, "Expected a matching tower coupon.");

        int? destination = null;
        if (requestedClearedFloor is { } requested)
        {
            if (ticket.ActionOperands is not [> 0 and < 100 and var cleared] || requested != cleared)
                throw new OpeningRejectedException(OpeningRejection.InvalidChoice, "Tower destination differs from the coupon.");
            destination = cleared + 1;
        }
        var id = session.CharacterId;
        var subject = await itemUse.FactsAsync(id, uses.CooldownFor(item.ItemId, rule), now, ct).ConfigureAwait(false);
        if (subject is not { Place: ItemUsePlace.Village or ItemUsePlace.SeriaRoom }
            || uses.Judge(rule, subject) != ItemUsability.Allowed
            || ticket.ExpiresAtUnixSeconds != 0 && now.ToUnixTimeSeconds() >= ticket.ExpiresAtUnixSeconds
            || ticket.BlockedInHardcore && (await conditions.FindAsync(id, ct).ConfigureAwait(false))?.HardcoreMode is not 0)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Tower coupon restrictions are not met.");

        var effects = await plans.ConsumptionAsync(slot, item, ct).ConfigureAwait(false);
        if (rule.DailyLimit is not null)
        {
            var previous = await states.UsageAsync(id, item.ItemId, ct).ConfigureAwait(false);
            var policy = await usage.RuleAsync(item.ItemId, ct).ConfigureAwait(false);
            var today = usage.StateOf(item.ItemId, previous, policy, now);
            if (today.DailyLimit != rule.DailyLimit || today.Remaining == 0)
                throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Tower coupon daily limit reached.");
            effects = effects.Add(new SetItemUsageStateEffect(item.ItemId, previous, new(checked(today.UsedCount + 1), now)));
        }
        var next = await tower.AdvanceByCouponAsync(id, destination, ct).ConfigureAwait(false);
        var result = await inventory.ApplyAsync(session, effects, now, footprint, ct).ConfigureAwait(false);
        return new(result.Inventory, next);
    }
}
