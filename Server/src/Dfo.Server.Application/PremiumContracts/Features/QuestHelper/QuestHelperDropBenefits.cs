using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal sealed class QuestHelperDropBenefits(IPremiumServiceDomainService premiums)
    : IGameplayBenefitSource<AccountId>
{
    internal const string Source = "quest-helper";

    public async ValueTask<GameplayBenefitBatch> DescribeAsync(AccountId account, DateTimeOffset at, CancellationToken ct)
    {
        var active = await QuestHelperContract.IsActiveAsync(premiums.For(account), ct).ConfigureAwait(false);
        return new(Source, GameplayBenefitScope.For(account),
            active ? [new("quest-materials", "quest helper", 0, new QuestHelperDropBenefit())] : []);
    }
}
