using System.Collections.Immutable;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Application.Characters;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Quests;

internal static class FirstAdvancementEffects
{
    internal static async ValueTask AppendAsync(ImmutableArray<DomainEffect>.Builder effects, ICharacterStatRuleService stats,
        ICharacterSkillRuleService skills, CharacterCareer beforeCareer, byte grow, byte level, CharacterSkillFacts? pages,
        CharacterSkillBuilds? snapshots, IReadOnlyDictionary<int, byte> expertGrants, CancellationToken ct)
    {
        if (beforeCareer.GrowType != 0 || beforeCareer.Awakening != 0) throw new InvalidOperationException("Character is already advanced.");
        var career = new CharacterCareer(beforeCareer.Job, grow);
        await stats.InitializeAsync(ct).ConfigureAwait(false);
        _ = stats.GetStats(career, level);
        var skillFacts = pages ?? throw new InvalidOperationException("Skill state is unavailable.");
        var builds = snapshots ?? throw new InvalidOperationException("Skill builds are unavailable.");
        _ = skills.GetLedger(career, level, skillFacts.Pages, skillFacts.PointBasis);
        effects.Add(new SetCharacterGrowTypeEffect(beforeCareer.Job, 0, grow));
        effects.Add(new MaterializeSkillBuildsEffect(builds.Active, [.. builds.Builds]));
        foreach (var page in skillFacts.Pages.OrderBy(x => x.PageIndex))
        {
            foreach (var old in page.Skills)
                effects.Add(new SetLearnedSkillEffect(page.PageIndex, old.Slot, checked((int)old.SkillId), old.Level, null));
            var occupied = new HashSet<int>();
            foreach (var rule in skills.GetAll(career.Job).OrderBy(x => x.SkillId))
            {
                var sourceGrant = expertGrants.GetValueOrDefault(rule.SkillId);
                var free = CharacterSkillGrantRules.MinimumLevel(rule, career, level, sourceGrant);
                if (free <= 0) continue;
                var slot = CharacterSkillGrantRules.Slot(rule, occupied, sourceGrant)
                    ?? throw new InvalidDataException("No slot for a granted skill.");
                effects.Add(new SetLearnedSkillEffect(page.PageIndex, slot, rule.SkillId, null, checked((byte)free)));
                occupied.Add(slot);
            }
        }
    }
}
