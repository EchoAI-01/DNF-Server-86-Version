using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.PremiumContracts;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Accounts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class GrowthContract
{
    internal static readonly ContractId Id = new("growth");
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.GrowthContract,
        InitializationName: "成长之契约", SoldDirectly: true,
        Contributions: [ContractContribution.Benefit<MonsterDropContext, GrowthBossDropBenefits>(GrowthBossDropBenefits.Source)],
        Experience: ExperienceContribution);

    private static long? ExperienceExpiry(IReadOnlyList<AccountPremiumEntryState> entries,
        DateTimeOffset at, ExperienceEvent occasion)
    {
        var term = entries.SingleOrDefault(item => item.PremiumType == Definition.ExpiryKey);
        return occasion is ExperienceEvent.MonsterKill or ExperienceEvent.DungeonClear
            && term is { } growth && growth.ExpiresAtUnixSeconds > at.ToUnixTimeSeconds()
                ? growth.ExpiresAtUnixSeconds : null;
    }

    private static GameplayBenefit? ExperienceContribution(IReadOnlyList<AccountPremiumEntryState> entries,
        DateTimeOffset at, ExperienceEvent occasion, IPremiumServiceRuleService rules)
    {
        if (ExperienceExpiry(entries, at, occasion) is not { } expiry) return null;
        var rate = rules.GrowthExperienceBonusRate;
        return rate > 0 ? DungeonExperienceBenefits.Entry("growth-contract", "growth contract", 200, occasion,
            rate, ExperienceBonusKind.GrowthContract, DateTimeOffset.FromUnixTimeSeconds(expiry)) : null;
    }
}
