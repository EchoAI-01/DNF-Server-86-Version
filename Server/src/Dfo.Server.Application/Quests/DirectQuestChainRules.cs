using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Quests;

internal static class DirectQuestChainRules
{
    // Never choose a profession or answer on the caller's behalf. Only one unambiguous prerequisite path may be filled.
    internal static (IReadOnlyList<int> Selected, byte? Grow) Resolve(IReadOnlyList<QuestDefinition> definitions,
        QuestStateFacts state, CharacterCareer career, byte level, int terminal, bool includePrerequisites)
    {
        var catalog = definitions.ToDictionary(q => q.QuestId);
        var marks = state.Cleared.Where(x => x.Mark != 0).ToDictionary(x => x.QuestId, x => (int)x.Mark);
        var carried = state.Carried.Select(x => x.QuestId).ToHashSet();
        var visiting = new HashSet<int>();
        var selected = new List<int>();
        byte? grow = null;
        Visit(terminal);
        return (selected, grow);

        void Visit(int id)
        {
            if (marks.ContainsKey(id)) return;
            if (!visiting.Add(id) || !catalog.TryGetValue(id, out var q) || id is <= 0 or >= 30000
                || q.Grade is not (QuestGrade.Epic or QuestGrade.Side or QuestGrade.CommonUnique or QuestGrade.System
                    or QuestGrade.Normal or QuestGrade.Achievement)
                || q.IsEventOnly == true || q.IsStoryBookChapter || q.IsManagedByAchievement
                || q.ExpertJobRequirement is not null || q.CreatureKindRequirement is not null || q.CreatureLevelRequirement is not null
                || q.CollisionQuestIds.Any(carried.Contains)
                || QuestClearCouponRuleService.Select([q], level, career.Job, career.GrowType, [], q.Grade.Value).Count != 1)
                throw Invalid();

            if (q.JobChangeQuestCode == 1 && id == terminal && career.GrowType == 0 && career.Awakening == 0
                && q.JobRestriction is { IsExactAll: false, IsValid: true }
                && q.Rewards is [{ Kind: QuestRewardKind.GrowType, Values: [>= 1 and <= 15 and var value] }])
                grow = (byte)value;
            else if (q.JobChangeQuestCode is not null || q.Rewards.Any(x => x.Kind is not (QuestRewardKind.Item or QuestRewardKind.Title)))
                throw Invalid();

            if (!QuestAvailabilityRuleService.MatchesQuestProgress(q, marks))
            {
                if (!includePrerequisites || q.CompletedQuestPrerequisiteGroups is not [var required]) throw Invalid();
                foreach (var prerequisite in required) Visit(prerequisite);
                if (!QuestAvailabilityRuleService.MatchesQuestProgress(q, marks)) throw Invalid();
            }
            marks.Add(id, 1);
            selected.Add(id);
        }

        static OpeningRejectedException Invalid() => new(OpeningRejection.InvalidChoice, "Ineligible or ambiguous direct quest chain.");
    }
}
