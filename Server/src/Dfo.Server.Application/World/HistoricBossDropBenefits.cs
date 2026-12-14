using System.Collections.Immutable;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Data.Characters;

namespace Dfo.Server.Application.World;

internal sealed record BossPotionRoll(int Percent, ImmutableDictionary<CharacterId, Guid> Holders,
    int LeaderLevel) : IGameplayBenefitEffect;

internal sealed class HistoricBossDropBenefits(PotionBuffDomainService potions, ICharacterDomainService characters)
    : IGameplayBenefitSource<DungeonCellCreationContext>
{
    public async ValueTask<GameplayBenefitBatch> DescribeAsync(DungeonCellCreationContext context, DateTimeOffset at, CancellationToken ct)
    {
        var scope = DropBenefitScopes.Run(context.RunId);
        const string source = "historic-site";
        if (context.Layout.IsPractice || context.Layout.Mode.Kind != DungeonRunKind.Ordinary
            || context.Layout.KindOf(context.Cell) != DungeonRoomKind.Boss)
            return new(source, scope, []);
        var eligible = context.Participants.Select(p => (p.CharacterId, Potion: potions.BossOf(p.CharacterId)))
            .Where(p => p.Potion?.Definition.Applies(context.Layout.BasisLevel) == true).ToArray();
        if (eligible.Length == 0) return new(source, scope, []);
        // Ground loot is shared. Only the strongest tier contributes and spends charges.
        var percent = eligible.Max(p => p.Potion!.Definition.Percent);
        var holders = eligible.Where(p => p.Potion!.Definition.Percent == percent)
            .ToImmutableDictionary(p => p.CharacterId, p => p.Potion!.Instance);
        var leader = context.Participants.Single(p => p.IsLeader);
        var progress = await characters.Get(leader.CharacterId).ProgressAsync(ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Missing leader progression for the boss pool.");
        return new(source, scope, new GameplayBenefit("historic-boss", "historic site potion", 503,
            new BossPotionRoll(percent, holders, progress.Level)));
    }
}
