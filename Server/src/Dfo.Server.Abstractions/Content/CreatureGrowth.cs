using System.Collections.Immutable;

namespace Dfo.Server.Abstractions.Content;

public enum CreatureGrowthKind { Fixed = 1, SelectAttribute = 2, Reroll = 3, ChangeAttribute = 4 }

public sealed record CreatureGrowthRule(CreatureGrowthKind Kind, int Cost,
    ImmutableArray<int> Targets, ImmutableArray<int> Weights);

public interface ICreatureGrowthSource
{
    CreatureGrowthRule? Find(int group, int material, int pet, CreatureGrowthKind kind);
}
