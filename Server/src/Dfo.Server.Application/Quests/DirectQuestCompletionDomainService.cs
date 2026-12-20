using System.Collections.Immutable;
using Dfo.Server.Abstractions.ExpertJobs;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Benefits;
using Dfo.Server.Application.World;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Persistence;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Abstractions.Achievements;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;

namespace Dfo.Server.Application.Quests;

internal abstract record DirectQuestTarget
{
    internal sealed record Single(int QuestId) : DirectQuestTarget;
    internal sealed record Chain(int TerminalId) : DirectQuestTarget;
    internal sealed record AcceptedEpic(ushort QuestId, StackableActionDefinition Ticket) : DirectQuestTarget;
    internal sealed record Grade(int ItemId) : DirectQuestTarget;
    internal sealed record Listed(int ItemId) : DirectQuestTarget;
    internal sealed record Titles(bool ExcludeSpecialDungeons) : DirectQuestTarget;
    internal sealed record Awakening(AwakeningCouponStage Stage, bool AllowsSelf) : DirectQuestTarget;
}

internal sealed record DirectQuestResult(QuestClearCouponResult Clearance, QuestCompletionReceipt? HandIn);

/// <summary>Resolve direct grants in the caller's transaction without simulating NPC turn-ins or daily challenges.</summary>
internal sealed class DirectQuestCompletionDomainService(
    ICharacterDomainService characters, ICharacterConditionTable conditions, DirectQuestCompletionRuleService direct,
    IConsumableStateDomainService states, IQuestClearancePlanRuleService clearance,
    IQuestClearCouponRuleService rules, ListedQuestClearTicketRuleService listedTickets, IQuestFactsDomainService questFacts,
    IAchievementDomainService achievements,
    ICharacterSkillStateDomainService skillState, ICharacterSkillRuleService skills, ICharacterStatRuleService stats,
    IExpertJobQueryDomainService expertJobs,
    IExperienceRuleService experience, GameplayBenefitsQuery<QuestExperienceBenefitContext> experienceBenefits,
    IOpeningInventoryDomainService inventory)
{
    public async ValueTask<DirectQuestResult> CompleteDirectlyAsync(SelectedSessionIdentity session,
        DirectQuestTarget target, DateTimeOffset now, IEffectFootprintRecorder footprint, CancellationToken ct,
        ImmutableArray<DomainEffect> costs = default)
    {
        footprint.DemandEffects(new(session.AccountId, session.CharacterId, session));
        var id = session.CharacterId;
        var character = characters.Get(id);
        var identity = await character.IdentityAsync(ct).ConfigureAwait(false);
        var progress = await character.ProgressAsync(ct).ConfigureAwait(false);
        if (identity is null || progress is null || identity.CharacterId != id)
            throw new OpeningRejectedException(OpeningRejection.ItemUnusable, "Character identity or progress unavailable.");
        var state = await states.QuestsAsync(session.AccountId, id, ct).ConfigureAwait(false);
        var before = CharacterCareer.FromPacked(identity.Job, identity.GrowType);
        var level = progress.Level;
        var cleared = state.Cleared.Where(x => x.Mark != 0).Select(x => new ClearedQuest(x.QuestId, x.Mark)).ToArray();
        IReadOnlyList<int> selected;
        byte? grow = null;
        QuestDefinition? epic = null;
        switch (target)
        {
            case DirectQuestTarget.Single or DirectQuestTarget.Chain:
                var terminal = target is DirectQuestTarget.Single single ? single.QuestId : ((DirectQuestTarget.Chain)target).TerminalId;
                (selected, grow) = await direct.ChainAsync(state, before, level, terminal, target is DirectQuestTarget.Chain, ct)
                    .ConfigureAwait(false);
                break;
            case DirectQuestTarget.AcceptedEpic(var quest, var ticket):
                epic = await direct.AcceptedEpicAsync(state, before, level, quest, ticket, ct).ConfigureAwait(false);
                selected = [quest];
                break;
            case DirectQuestTarget.Grade grade:
                var condition = await conditions.FindAsync(id, ct).ConfigureAwait(false);
                selected = await rules.SelectAsync(grade.ItemId, level, identity.Job, identity.GrowType,
                    condition?.HardcoreMode, cleared, now, ct).ConfigureAwait(false);
                break;
            case DirectQuestTarget.Listed listed:
                var subject = await questFacts.SubjectAsync(session.AccountId, id, ct).ConfigureAwait(false);
                selected = await listedTickets.SelectAsync(listed.ItemId, subject, now, ct).ConfigureAwait(false);
                break;
            case DirectQuestTarget.Titles titles:
                selected = await direct.TitlesAsync(before, level, cleared, titles.ExcludeSpecialDungeons, ct).ConfigureAwait(false);
                break;
            case DirectQuestTarget.Awakening awakening:
                selected = await direct.AwakeningChainAsync(id, before, level, state, awakening.Stage, awakening.AllowsSelf, ct)
                    .ConfigureAwait(false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(target));
        }

        var plan = await clearance.BuildAsync(state, selected, ct).ConfigureAwait(false);
        var effects = plan.Effects.ToBuilder();
        if (!costs.IsDefaultOrEmpty) effects.InsertRange(0, costs);
        if (grow is { } profession)
        {
            var job = await expertJobs.ReadAsync(id, ct).ConfigureAwait(false);
            var expert = await expertJobs.DescribeAsync(job, ct).ConfigureAwait(false);
            await FirstAdvancementEffects.AppendAsync(effects, stats, skills, before, profession, level,
                await skillState.ReadAsync(id, ct).ConfigureAwait(false),
                await skillState.BuildsAsync(id, ct).ConfigureAwait(false),
                expert?.GrantedSkills ?? ImmutableDictionary<int, byte>.Empty, ct).ConfigureAwait(false);
        }
        if (target is DirectQuestTarget.Awakening advance)
            await AwakeningEffects.AppendAsync(effects, stats, skills, before, (byte)advance.Stage, level, level,
                await skillState.ReadAsync(id, ct).ConfigureAwait(false),
                await skillState.BuildsAsync(id, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        ExperienceAwardDecision? xp = null;
        if (epic is not null)
        {
            var amount = direct.ExperienceFor(epic, level);
            var declared = await experienceBenefits.ReadAtAsync(new(identity, epic), now, ct,
                GameplayBenefitScope.Global, GameplayBenefitScope.For(id)).ConfigureAwait(false);
            var modifiers = ExperienceRuleService.ModifiersFor(ExperienceEvent.QuestCompletion,
                declared.Effects<ExperienceBenefit>().ToImmutableArray());
            xp = experience.DecideAward(progress, ExperienceRuleService.ApplyBonuses(new ExperienceBreakdown(Base: amount), modifiers));
            effects.Add(new CharacterExperienceEffect(xp));
        }
        var result = await inventory.ApplyAsync(session, effects.ToImmutable(), now, footprint, ct).ConfigureAwait(false);
        await achievements.PrepareAsync(id, xp?.Award.Level ?? level, ct).ConfigureAwait(false);
        if (grow is not null || target is DirectQuestTarget.Awakening)
            await achievements.UnlockSatisfiedAchievementsAsync(id, ct).ConfigureAwait(false);

        QuestCompletionReceipt? handIn = null;
        if (epic is not null)
        {
            var after = await states.QuestsAsync(session.AccountId, id, ct).ConfigureAwait(false);
            var projection = new QuestProgressSnapshot(after.Carried.Select(x => new CarriedQuest(x.Slot, x.QuestId, x.TriggerValue)).ToArray());
            handIn = new(true, checked((ushort)epic.QuestId), epic.ObjectiveTypeCode, xp!.Award, result.Applied, projection, null);
        }
        return new(new(result.Inventory, plan.Completed,
            plan.Effects.Any(effect => effect is SetClearedQuestEffect { GrantsPermanentAttributes: true }
                or OpenExtraEquipmentSlotEffect)), handIn);
    }
}
