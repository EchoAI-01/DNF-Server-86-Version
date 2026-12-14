using Dfo.Server.Application.Inventory;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Pvp;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Settlement;

internal sealed class DuelExperienceBookSettlementDomainService(IOpeningInventoryDomainService inventory,
    StackableActionRuleService actions, ICharacterItemUseDomainService itemUse, IItemUseRuleService uses,
    ICharacterConditionTable conditions, ISpecialConsumableEffectPlanRuleService plans,
    IPvpGradeGrantDomainService grades, IPvpRecordDomainService records) : IDuelExperienceBookSettlementDomainService
{
    public async ValueTask<DuelExperienceBookResult> UseAsync(SelectedSessionIdentity session, BusinessSlot slot,
        DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var item = await inventory.SourceAsync(session, slot, now, ct).ConfigureAwait(false);
        if (await actions.MatchAsync(item.ItemId, "[add mileage]", ct).ConfigureAwait(false) is not
                { ActionOperands: [0], PvpExperience: > 0 } book
            || await uses.RuleForAsync(item.ItemId, ct).ConfigureAwait(false) is not
                { IsReadable: true, Action: "[add mileage]", StackableType: "[etc]", IsConsumedOnUse: true, DailyLimit: null } rule
            || uses.CooldownFor(item.ItemId, rule) is not null)
            throw new OpeningRejectedException(OpeningRejection.WrongItem, "Expected a duel experience book.");

        var id = session.CharacterId;
        var subject = await itemUse.FactsAsync(id, null, now, ct).ConfigureAwait(false);
        if (subject is not { Place: ItemUsePlace.Village or ItemUsePlace.SeriaRoom }
            || uses.Judge(rule, subject) != ItemUsability.Allowed
            || book.ExpiresAtUnixSeconds != 0 && now.ToUnixTimeSeconds() >= book.ExpiresAtUnixSeconds
            || book.BlockedInHardcore && (await conditions.FindAsync(id, ct).ConfigureAwait(false))?.HardcoreMode is not 0)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Duel book restrictions are not met.");

        var effects = await plans.ConsumptionAsync(slot, item, ct).ConfigureAwait(false);
        if (!await grades.TryGrantAsync(id, book.PvpExperience, ct).ConfigureAwait(false))
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Cannot increase duel grade experience.");
        var result = await inventory.ApplyAsync(session, effects, now, footprint, ct).ConfigureAwait(false);
        return new(result.Inventory, await records.ViewAsync(id, ct).ConfigureAwait(false));
    }
}
