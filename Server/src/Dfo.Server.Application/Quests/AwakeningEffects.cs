using System.Collections.Immutable;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.Quests;

internal static class AwakeningEffects
{
    // Both the quest and the coupon retain every existing build and merge only new free grants.
    internal static async ValueTask<byte> AppendAsync(ImmutableArray<DomainEffect>.Builder effects,
        ICharacterStatRuleService stats, ICharacterSkillRuleService skills, CharacterCareer before, byte awakening,
        byte previousLevel, byte level, CharacterSkillFacts? skillFacts, CharacterSkillBuilds? builds, CancellationToken ct)
    {
        var career = new CharacterCareer(before.Job, before.GrowType, awakening);
        await stats.InitializeAsync(ct).ConfigureAwait(false);
        _ = stats.GetStats(career, level);
        ArgumentNullException.ThrowIfNull(skillFacts);
        ArgumentNullException.ThrowIfNull(builds);
        _ = skills.GetLedger(career, level, skillFacts.Pages, skillFacts.PointBasis);
        effects.Add(new SetCharacterAwakeningEffect(before.Job, before.PackedGrowType, career.PackedGrowType));
        effects.Add(new MaterializeSkillBuildsEffect(builds.Active, [.. builds.Builds]));
        foreach (var page in skillFacts.Pages.OrderBy(x => x.PageIndex))
        {
            var occupied = page.Skills.Select(x => (int)x.Slot).ToHashSet();
            foreach (var rule in skills.GetAll(career.Job).OrderBy(x => x.SkillId))
            {
                var free = rule.GetFreeLevel(career, level);
                if (free <= rule.GetFreeLevel(before, previousLevel)) continue;
                var learned = page.Skills.SingleOrDefault(x => x.SkillId == rule.SkillId);
                if (learned is not null)
                {
                    if (learned.Level < free)
                        effects.Add(new SetLearnedSkillEffect(page.PageIndex, learned.Slot, rule.SkillId, learned.Level, checked((byte)free)));
                }
                else
                {
                    var slot = rule.FindAvailableSlot(occupied) ?? throw new InvalidDataException("No slot for an awakening skill.");
                    effects.Add(new SetLearnedSkillEffect(page.PageIndex, slot, rule.SkillId, null, checked((byte)free)));
                    occupied.Add(slot);
                }
            }
        }
        return career.PackedGrowType;
    }
}
