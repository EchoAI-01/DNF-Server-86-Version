using Dfo.Server.Abstractions.Content;
using Dfo.Server.Application.Characters;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;

namespace Dfo.Server.Application.Quests;

internal static class AwakeningCouponRules
{
    // A21 distinguishes the two independent jobs from female swordman/male mage in its item job table.
    internal static QuestJobRequirement Family(byte job) => job switch
    {
        9 => QuestJobRequirement.DemonicSwordman,
        10 => QuestJobRequirement.CreatorMage,
        13 => QuestJobRequirement.DemonicLancer,
        _ => CharacterJobFamilies.Resolve(job),
    };

    // Only follow the current career's chain. A second awakening may repair its first-stage flags,
    // but must never finish other prerequisites such as the time-fragment quests.
    internal static IReadOnlyList<int> SecondChain(IReadOnlyList<QuestDefinition> definitions, CharacterCareer career,
        byte level, int firstTerminal, bool allowsSelf = false) =>
        StageChain(definitions, career, level, allowsSelf, firstTerminal);

    internal static IReadOnlyList<int> FirstChain(IReadOnlyList<QuestDefinition> definitions, CharacterCareer career, byte level, bool allowsSelf = false) =>
        StageChain(definitions, career, level, allowsSelf, null);

    private static IReadOnlyList<int> StageChain(IReadOnlyList<QuestDefinition> definitions, CharacterCareer career,
        byte level, bool allowsSelf, int? firstTerminal)
    {
        var stage = firstTerminal.HasValue ? 2 : 1;
        bool GrantsStage(QuestDefinition q) => q.Rewards.Any(r =>
            r.Kind == QuestRewardKind.AwakeningType && r.Values is [var value] && value == stage);
        var family = Family(career.Job);
        if (family == QuestJobRequirement.Unrecognized)
            throw InvalidChain();
        if (career.Job is 9 or 10)
        {
            // The time-fragment prerequisite is a separate quest, not part of self-awakening.
            if (!allowsSelf || career.GrowType != 0) throw InvalidChain();
            var self = definitions.Where(q => q.TargetCharacterRestriction is { IsValid: true } target
                && target.JobFamilies.Contains(family) && q.Grade == QuestGrade.Realization
                && q.RequiredLevel is { } range && range.Minimum <= level
                && GrantsStage(q) && (firstTerminal is not { } first
                    || q.CompletedQuestPrerequisiteGroups.Any(group => group.Contains(first)))).ToArray();
            return self is [{ QuestId: > 0 and < 30000 and var selfId }] ? [selfId] : throw InvalidChain();
        }
        if (career.GrowType == 0) throw InvalidChain();
        var candidates = definitions.Where(q => q.JobChangeQuestCode == stage + 1 && q.GrowTypeRequirement == career.GrowType
            && q.JobRestriction is { IsValid: true, IsExactAll: false } jobs && jobs.JobFamilies.Contains(family))
            .ToDictionary(q => q.QuestId);
        var ends = candidates.Values.Where(GrantsStage).ToArray();
        if (ends.Length != 1) throw InvalidChain();
        var current = ends[0];
        var chain = new List<int>();
        while (true)
        {
            if (current.QuestId is <= 0 or >= 30000 || chain.Contains(current.QuestId)
                || current.RequiredLevel is not { } range || range.Minimum > level)
                throw InvalidChain();
            chain.Add(current.QuestId);
            if (current.CompletedQuestPrerequisiteGroups.Count == 0)
            {
                if (firstTerminal.HasValue) throw InvalidChain();
                break;
            }
            if (firstTerminal is { } terminal && current.CompletedQuestPrerequisiteGroups is [[var previous]]
                && previous == terminal) break;
            if (current.CompletedQuestPrerequisiteGroups is not [[var id]] || !candidates.TryGetValue(id, out current))
                throw InvalidChain();
        }
        chain.Reverse();
        return chain;

        static OpeningRejectedException InvalidChain() =>
            new(OpeningRejection.UnsupportedContent, "Missing or ambiguous awakening chain.");
    }
}
