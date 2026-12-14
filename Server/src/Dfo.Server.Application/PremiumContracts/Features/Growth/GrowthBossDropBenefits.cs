using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.World;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal sealed class GrowthBossDropBenefits(IPremiumServiceDomainService premiums, IPremiumServiceRuleService rules)
    : IGameplayBenefitSource<MonsterDropContext>
{
    internal const string Source = "premium-services";

    public async ValueTask<GameplayBenefitBatch> DescribeAsync(
        MonsterDropContext context, DateTimeOffset at, CancellationToken ct)
    {
        if (context.PartyMemberCount is < 1 or > 4) throw new ArgumentOutOfRangeException(nameof(context));

        var holders = 0;
        foreach (var participant in context.Participants)
            if (await premiums.For(participant.AccountId).IsActiveAsync(GrowthContract.Definition.Service, ct)
                .ConfigureAwait(false))
                holders++;

        var percent = rules.GrowthBossEquipmentBonusPercent(holders);
        return new(Source, DropBenefitScopes.Run(context.RunId),
            percent > 0 ? [new("growth-boss-equipment", "growth contract", 0, new BossEquipmentDropBenefit(percent))] : []);
    }
}
