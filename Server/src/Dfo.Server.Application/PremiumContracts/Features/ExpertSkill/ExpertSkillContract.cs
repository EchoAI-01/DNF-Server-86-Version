using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.PremiumContracts;
using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class ExpertSkillContract
{
    private const PremiumBenefit Benefit = PremiumBenefit.LearnSkillsEarly;
    internal static readonly ContractId Id = new("expert-skill");
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.ExpertSkillContract,
        InitializationName: "达人之契约", SoldDirectly: true, Benefit: Benefit);

    internal static async ValueTask<int> LearningAllowanceAsync(IAccountPremiumServices account,
        IPremiumServiceRuleService rules, CancellationToken ct) =>
        await account.IsActiveAsync(Definition.Service, ct).ConfigureAwait(false)
            ? rules.LevelAllowance(Benefit) : 0;

    // Entry correction recognizes any held premium with a positive PVF [over skill] value.
    internal static async ValueTask<bool> RequiresReconciliationAsync(IPremiumServiceDomainService premiums,
        AccountId accountId, IReadOnlySet<int> overSkillPremiumTypes, CancellationToken ct)
    {
        if (overSkillPremiumTypes.Count == 0)
            return false;
        var account = premiums.For(accountId);
        var held = await account.ReadAsync(ct).ConfigureAwait(false);
        var types = held.Where(row => overSkillPremiumTypes.Contains(row.PremiumType))
            .Select(row => row.PremiumType).Distinct().ToArray();
        foreach (var type in types)
            if (await account.IsActiveAsync((PremiumServiceType)type, ct).ConfigureAwait(false))
                return false;
        return types.Length > 0;
    }
}
