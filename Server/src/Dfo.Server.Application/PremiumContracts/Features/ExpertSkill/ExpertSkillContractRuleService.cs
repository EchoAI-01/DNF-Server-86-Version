using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;

namespace Dfo.Server.Application.Characters;

/// <summary>What an over-skill contract running out does to the levels it was holding up.</summary>
internal sealed class ExpertSkillContractRuleService : IExpertSkillContractRuleService
{
    /// <remarks>
    /// A skill the advancement cannot learn at all, and one whose level is fixed rather than
    /// bought, are both left alone. A free grant can hold a level up on its own, so it raises the
    /// ceiling rather than being capped by it. A ceiling of nothing removes the row: the level
    /// only ever existed because of the contract.
    /// </remarks>
    public IReadOnlyList<ExpertSkillCap> CapsFor(
        IReadOnlyList<(int Page, int Slot, int SkillId, int Level)> skills,
        IReadOnlyDictionary<int, SkillPointCostDefinition> definitions,
        IReadOnlyDictionary<int, byte> freeBaseline)
    {
        ArgumentNullException.ThrowIfNull(skills);
        ArgumentNullException.ThrowIfNull(definitions);
        ArgumentNullException.ThrowIfNull(freeBaseline);
        var caps = new List<ExpertSkillCap>();
        foreach (var (page, slot, skillId, level) in skills)
        {
            if (!definitions.TryGetValue(skillId, out var definition) || definition.IsFixedLevel)
            {
                continue;
            }

            if (definition.OrdinaryMaximumLevel is not { } maximum)
            {
                continue;
            }

            if (freeBaseline.TryGetValue(skillId, out var free) && free > maximum)
            {
                maximum = free;
            }

            if (level <= maximum)
            {
                continue;
            }

            caps.Add(new ExpertSkillCap(
                checked((byte)page), checked((short)slot), maximum <= 0 ? null : maximum));
        }

        return caps;
    }
}
