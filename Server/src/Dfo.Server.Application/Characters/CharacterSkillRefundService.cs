using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Application.PremiumContracts.Features;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Characters;

internal sealed class CharacterSkillRefundService(
    ICharacterBusinessInventoryDomainService businessInventories,
    IOpeningInventoryDomainService inventory,
    ICharacterSkillResetRuleService resetRules,
    TimeProvider clock,
    ISpecialConsumableEffectPlanRuleService effectPlans,
    IPremiumServiceDomainService premiums,
    ILetheContractDomainService letheContracts,
    IOnlineCharacterRuntimeDomainService onlineCharacters,
    ICharacterSkillTable skills)
{
    public async ValueTask<CharacterSkillLearningResult> ApplyAsync(SelectedSessionIdentity session,
        SkillGroup group, SkillBuildId build, IReadOnlyList<CharacterSkillLearningChange> changes,
        CharacterSkillFacts facts, IReadOnlyList<CharacterSkillState> current, int learningLevel,
        IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        var decision = effectPlans.RefundSkills(facts, build.Value, changes, learningLevel);
        if (decision.Rejection != CharacterSkillLearningRejection.None)
            return new(decision.Rejection);

        // The duel group refunds for free. A21 duel-lobby merchant Aisha (npc/Chobung.npc) announces that duel
        // skill-point resets are free, so no River of Lethe and no reset item is required or consumed here.
        if (group == SkillGroup.Duel)
        {
            await WriteAsync(session, group, build, decision.Changed, current, footprint, ct).ConfigureAwait(false);
            return new(CharacterSkillLearningRejection.None,
                new(session, build.Value, decision.Changed, decision.Ledger!));
        }

        // Live A21 skill window reset/refund sends CMD 0x001D with refund=1 even while Lethe contract (type 33)
        // is active. Honor Lethe contract first in PvE town so River of Lethe (item 3) is neither required nor consumed.
        if (group == SkillGroup.Pve
            && onlineCharacters.StandingOf(session) is not null
            && await LetheContract.IsActiveAsync(premiums.For(session.AccountId), ct)
                .ConfigureAwait(false))
        {
            var captured = await letheContracts.EnsureCapturedOnActivationAsync(
                session.AccountId, session.CharacterId, ct).ConfigureAwait(false);
            await WriteAsync(session, group, build, decision.Changed, current, footprint, ct).ConfigureAwait(false);

            return new(CharacterSkillLearningRejection.None,
                new(session, build.Value, decision.Changed, decision.Ledger!) { CapturedLethePages = captured });
        }

        var at = clock.GetUtcNow();
        var itemStore = businessInventories.GetStore(session.CharacterId, BusinessInventoryStoreKind.Item);
        foreach (var space in new[] { BusinessInventorySpace.QuickSlot, BusinessInventorySpace.Consumable })
        {
            var bag = itemStore.FindContainer(space);
            if (bag is null)
                continue;
            var water = (await bag.GetAllAsync(ct).ConfigureAwait(false))
                .Where(item => item.IsPile && item.ItemId == resetRules.ConsumableItemId && item.Count > 0
                    && !item.Snapshot.Lifetime.IsExpired(at))
                .OrderBy(item => item.SlotIndex).FirstOrDefault();
            if (water is null)
                continue;

            var slot = new BusinessSlot(space, water.SlotIndex);
            var source = await inventory.SourceAsync(session, slot, at, ct).ConfigureAwait(false);
            var effects = await effectPlans.RefundAsync(slot, source, group, build.Value, current, decision.Changed, ct)
                .ConfigureAwait(false);
            var consumed = (await inventory.ApplyAsync(session, effects, at, footprint, ct).ConfigureAwait(false)).Inventory;
            return new(CharacterSkillLearningRejection.None, new(session, build.Value, decision.Changed, decision.Ledger!, consumed));
        }
        return new(CharacterSkillLearningRejection.ResetItemRequired);
    }

    private async ValueTask WriteAsync(SelectedSessionIdentity session, SkillGroup group, SkillBuildId build,
        IReadOnlyList<CharacterSkillState> changed, IReadOnlyList<CharacterSkillState> current,
        IEffectFootprintRecorder footprint, CancellationToken ct)
    {
        foreach (var skill in changed)
        {
            footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
            var previous = current.SingleOrDefault(x => x.SkillId == skill.SkillId);
            if (skill.Level == 0)
            {
                if (previous is not null
                    && await skills.RemoveAsync(session.CharacterId, build.Value, skill.Slot, ct, group)
                        .ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("The refunded skill row changed during its transaction.");
            }
            else if (previous is not null)
            {
                if (await skills.SetLevelAsync(session.CharacterId, build.Value, skill.Slot, skill.Level, ct, group)
                        .ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("The refunded skill row changed during its transaction.");
            }
            else
            {
                await skills.InsertAsync(session.CharacterId, build.Value, skill.Slot, (int)skill.SkillId, skill.Level, ct, group)
                    .ConfigureAwait(false);
            }
        }
    }
}
