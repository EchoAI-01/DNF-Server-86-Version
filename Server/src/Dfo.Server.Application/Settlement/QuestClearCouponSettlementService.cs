using Dfo.Server.Application.Inventory;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Application.Quests;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Settlement;

internal sealed class QuestClearCouponSettlementService(IOpeningInventoryDomainService inventory,
    ICharacterItemUseDomainService itemUse, IItemUseRuleService uses, StackableActionRuleService actions,
    ICharacterConditionTable conditions, ISpecialConsumableEffectPlanRuleService plans,
    DirectQuestCompletionDomainService quests) : IQuestClearCouponSettlementDomainService
{
    public ValueTask<QuestClearCouponResult> UseAsync(SelectedSessionIdentity session,
        BusinessSlot sourceSlot, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct) =>
        UseAsync(session, sourceSlot, now, footprint, Ticket.Grade, ct);

    public ValueTask<QuestClearCouponResult> UseListedTicketAsync(SelectedSessionIdentity session,
        BusinessSlot sourceSlot, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct) =>
        UseAsync(session, sourceSlot, now, footprint, Ticket.Listed, ct);

    public ValueTask<QuestClearCouponResult> UseAchievementTicketAsync(SelectedSessionIdentity session,
        BusinessSlot sourceSlot, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct) =>
        UseAsync(session, sourceSlot, now, footprint, Ticket.Titles, ct);

    private enum Ticket { Grade, Listed, Titles }

    private async ValueTask<QuestClearCouponResult> UseAsync(SelectedSessionIdentity session,
        BusinessSlot slot, DateTimeOffset now, IEffectFootprintRecorder footprint, Ticket kind, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var item = await inventory.SourceAsync(session, slot, now, ct).ConfigureAwait(false);
        if (kind == Ticket.Titles) await ValidateAsync(session, item.ItemId, "[achievement quest clear]", now, ct).ConfigureAwait(false);
        DirectQuestTarget target = kind switch
        {
            Ticket.Grade => new DirectQuestTarget.Grade(item.ItemId),
            Ticket.Listed => new DirectQuestTarget.Listed(item.ItemId),
            Ticket.Titles => new DirectQuestTarget.Titles(item.ItemId is 10006106 or 10006417),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        var result = await quests.CompleteDirectlyAsync(session, target, now, footprint, ct,
            await plans.ConsumptionAsync(slot, item, ct).ConfigureAwait(false)).ConfigureAwait(false);
        return result.Clearance;
    }

    public async ValueTask<QuestCompletionReceipt> UseSelectedAsync(SelectedSessionIdentity session, BusinessSlot slot,
        ushort quest, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        var item = await inventory.SourceAsync(session, slot, now, ct).ConfigureAwait(false);
        var ticket = await ValidateAsync(session, item.ItemId, "[quest clear coupon]", now, ct).ConfigureAwait(false);
        var result = await quests.CompleteDirectlyAsync(session, new DirectQuestTarget.AcceptedEpic(quest, ticket),
            now, footprint, ct, await plans.ConsumptionAsync(slot, item, ct).ConfigureAwait(false)).ConfigureAwait(false);
        return result.HandIn ?? throw new InvalidOperationException("Missing quest completion receipt.");
    }

    private async ValueTask<StackableActionDefinition> ValidateAsync(SelectedSessionIdentity session, int itemId, string action,
        DateTimeOffset now, CancellationToken ct)
    {
        if (await actions.MatchAsync(itemId, action, ct).ConfigureAwait(false) is not { } ticket
            || await uses.RuleForAsync(itemId, ct).ConfigureAwait(false) is not
                { IsReadable: true, StackableType: "[etc]", IsConsumedOnUse: true } rule || rule.Action != action)
            throw new OpeningRejectedException(OpeningRejection.WrongItem, "Expected a matching quest coupon.");
        var id = session.CharacterId;
        var subject = await itemUse.FactsAsync(id, uses.CooldownFor(itemId, rule), now, ct).ConfigureAwait(false);
        if (subject is not { Place: ItemUsePlace.Village or ItemUsePlace.SeriaRoom }
            || subject.Level < ticket.MinimumLevel || subject.Level > ticket.MaximumLevel
            || uses.Judge(rule, subject) != ItemUsability.Allowed
            || ticket.ExpiresAtUnixSeconds != 0 && now.ToUnixTimeSeconds() >= ticket.ExpiresAtUnixSeconds
            || ticket.BlockedInHardcore && (await conditions.FindAsync(id, ct).ConfigureAwait(false))?.HardcoreMode is not 0)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Quest coupon restrictions are not met.");
        return ticket;
    }
}
