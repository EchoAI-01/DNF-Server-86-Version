using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Content;
using Dfo.Server.Abstractions.PremiumContracts;

namespace Dfo.Server.Application.PremiumContracts.Features;

internal static class OverEquipmentContract
{
    private const PremiumBenefit Benefit = PremiumBenefit.EquipItemsEarly;
    internal static readonly ContractId Id = new("over-equipment");
    internal static readonly ContractDefinition Definition = new(Id, PremiumServiceType.OverEquipmentContract,
        InitializationName: "霸王之契约", SoldDirectly: true, Benefit: Benefit);

    internal static bool AppliesTo(ItemWorldClass itemClass) =>
        itemClass is ItemWorldClass.Equipment or ItemWorldClass.Avatar;

    internal static async ValueTask<bool> AllowsEarlyWearAsync(IAccountPremiumServices account,
        IPremiumServiceRuleService rules, int characterLevel, int requiredLevel, CancellationToken ct) =>
        await account.IsActiveAsync(Definition.Service, ct).ConfigureAwait(false)
        && (long)characterLevel + rules.LevelAllowance(Benefit) >= requiredLevel;
}
