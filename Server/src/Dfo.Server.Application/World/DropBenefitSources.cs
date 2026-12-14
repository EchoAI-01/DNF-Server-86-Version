using Dfo.Server.Application.Characters;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.World;

namespace Dfo.Server.Application.World;

internal sealed class LuckySharedDropBenefits(LuckyCharacterBenefitRuleService rules)
    : IGameplayBenefitSource<DungeonCellCreationContext>
{
    public ValueTask<GameplayBenefitBatch> DescribeAsync(
        DungeonCellCreationContext context, DateTimeOffset at, CancellationToken ct) =>
        ValueTask.FromResult(new GameplayBenefitBatch("lucky-character", DropBenefitScopes.Run(context.RunId),
            rules.SharedDrops(context.Participants)));
}

internal static class DropBenefitScopes
{
    internal static GameplayBenefitScope Run(DungeonRunId run) => new("dungeon-run", run.Value.ToString("D"));
}
