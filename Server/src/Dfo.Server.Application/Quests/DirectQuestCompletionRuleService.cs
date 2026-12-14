using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Settlement;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Application.Quests;

internal sealed class DirectQuestCompletionRuleService(IQuestContentRuleService quests,
    IQuestCompletionEffectRuleService completion, ILogger<DirectQuestCompletionRuleService> logger)
{
    public async ValueTask<(IReadOnlyList<int> Selected, byte? Grow)> ChainAsync(QuestStateFacts state,
        CharacterCareer before, byte level, int terminal, bool includePrerequisites, CancellationToken ct)
    {
        var (selected, grow) = DirectQuestChainRules.Resolve(await quests.AllAsync(ct).ConfigureAwait(false),
            state, before, level, terminal, includePrerequisites);
        foreach (var questId in selected)
            if (await quests.FindAsync(questId, ct).ConfigureAwait(false) is not { } definition
                || !completion.TitleRewardsHaveUnlockRules(definition))
                throw new OpeningRejectedException(OpeningRejection.UnsupportedContent, "Unmapped quest title.");
        return (selected, grow);
    }

    public async ValueTask<QuestDefinition> AcceptedEpicAsync(QuestStateFacts state, CharacterCareer before,
        byte level, ushort quest, StackableActionDefinition ticket, CancellationToken ct)
    {
        var epic = await quests.FindAsync(quest, ct).ConfigureAwait(false);
        if (epic is not { Grade: QuestGrade.Epic } || ticket.ExcludedEpicQuests is null
            || ticket.ExcludedEpicQuests.Contains(quest) || !state.Carried.Any(row => row.QuestId == quest)
            || epic.IsEventOnly == true || epic.JobChangeQuestCode is not null
            || epic.Rewards.Any(r => r.Kind != QuestRewardKind.Item)
            || QuestClearCouponRuleService.Select([epic], level, before.Job, before.PackedGrowType, []).Count == 0)
            throw new OpeningRejectedException(OpeningRejection.InvalidChoice, "An accepted eligible main quest is required.");
        return epic;
    }

    public uint ExperienceFor(QuestDefinition epic, byte level) =>
        QuestRewardRuleService.ExperienceFor(epic, quests.Parameters(), level);

    public async ValueTask<IReadOnlyList<int>> TitlesAsync(CharacterCareer before, byte level,
        IReadOnlyList<ClearedQuest> cleared, bool excludeSpecialDungeons, CancellationToken ct)
    {
        var candidates = (await quests.AllAsync(ct).ConfigureAwait(false))
            .Where(q => q.Grade == QuestGrade.Achievement && q.IsEventOnly != true && q.JobChangeQuestCode is null
                && q.QuestId is not (1332 or 3606 or 5853)
                && (!excludeSpecialDungeons || q.QuestId is < 10001 or > 10010)
                && q.Rewards.Count > 0 && q.Rewards.All(r => r.Kind == QuestRewardKind.Title)
                && completion.TitleRewardsHaveUnlockRules(q)).ToArray();
        return QuestClearCouponRuleService.Select(candidates, level, before.Job, before.PackedGrowType,
            cleared, QuestGrade.Achievement);
    }

    public async ValueTask<IReadOnlyList<int>> AwakeningChainAsync(CharacterId id, CharacterCareer before, byte level,
        QuestStateFacts state, AwakeningCouponStage stage, bool allowsSelf, CancellationToken ct)
    {
        var definitions = await quests.AllAsync(ct).ConfigureAwait(false);
        var first = AwakeningCouponRules.FirstChain(definitions, before, level, allowsSelf);
        bool Completed(int questId) => state.Cleared.Any(row => row.QuestId == questId && row.Mark != 0);
        if (before.Awakening == 0 && Completed(first[^1]))
            logger.LogWarning("Character {CharacterId} has completed awakening quest {QuestId} but remains unawakened",
                id, first[^1]);
        if (before.Awakening != (byte)stage - 1)
            throw new OpeningRejectedException(OpeningRejection.InvalidChoice, "Awakening stage mismatch.");

        IReadOnlyList<int> chain = stage == AwakeningCouponStage.First ? first :
            [.. first, .. AwakeningCouponRules.SecondChain(definitions, before, level, first[^1], allowsSelf)];
        if (Completed(chain[^1]))
            throw new OpeningRejectedException(OpeningRejection.InvalidChoice, "Awakening already completed.");
        return chain;
    }
}
