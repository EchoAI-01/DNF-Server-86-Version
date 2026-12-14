using Dfo.Server.Application.Inventory;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Application.Quests;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Settlement;

internal sealed class AwakeningCouponSettlementDomainService(IOpeningInventoryDomainService inventory,
    ICharacterDomainService characters, ICharacterItemUseDomainService itemUse, IItemUseRuleService uses,
    StackableActionRuleService actions, ICharacterConditionTable conditions,
    ISpecialConsumableEffectPlanRuleService plans, DirectQuestCompletionDomainService quests)
    : IAwakeningCouponSettlementDomainService
{
    public async ValueTask<QuestClearCouponResult> UseAsync(SelectedSessionIdentity session, BusinessSlot slot,
        AwakeningCouponStage stage, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var item = await inventory.SourceAsync(session, slot, now, ct).ConfigureAwait(false);
        var action = stage switch
        {
            AwakeningCouponStage.First => "[first awaken clear]",
            AwakeningCouponStage.Second => "[second awaken clear]",
            _ => throw new ArgumentOutOfRangeException(nameof(stage)),
        };
        if (await actions.MatchAsync(item.ItemId, action, ct).ConfigureAwait(false) is not { } ticket
            || await uses.RuleForAsync(item.ItemId, ct).ConfigureAwait(false) is not
                { IsReadable: true, StackableType: "[etc]", IsConsumedOnUse: true } rule || rule.Action != action)
            throw new OpeningRejectedException(OpeningRejection.WrongItem, "Expected a matching awakening coupon.");

        var id = session.CharacterId;
        var identity = await characters.Get(id).IdentityAsync(ct).ConfigureAwait(false)
            ?? throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Missing character.");
        var before = CharacterCareer.FromPacked(identity.Job, identity.GrowType);
        var subject = await itemUse.FactsAsync(id, uses.CooldownFor(item.ItemId, rule), now, ct).ConfigureAwait(false);
        if (subject is not { Level: >= 50, Place: ItemUsePlace.Village or ItemUsePlace.SeriaRoom }
            || stage == AwakeningCouponStage.Second && subject.Level < 75
            || uses.Judge(rule, subject with { JobFamily = AwakeningCouponRules.Family(before.Job) }) != ItemUsability.Allowed
            || ticket.ExpiresAtUnixSeconds != 0 && now.ToUnixTimeSeconds() >= ticket.ExpiresAtUnixSeconds
            || ticket.BlockedInHardcore && (await conditions.FindAsync(id, ct).ConfigureAwait(false))?.HardcoreMode is not 0)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Awakening coupon restrictions are not met.");

        var result = await quests.CompleteDirectlyAsync(session,
            new DirectQuestTarget.Awakening(stage, ticket.ActionOperands is [_, 1]), now, footprint, ct,
            await plans.ConsumptionAsync(slot, item, ct).ConfigureAwait(false)).ConfigureAwait(false);
        return result.Clearance;
    }
}
