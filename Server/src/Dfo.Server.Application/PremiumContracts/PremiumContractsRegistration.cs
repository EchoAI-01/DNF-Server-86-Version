using Dfo.Server.Application.PremiumContracts.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.PremiumContracts;

internal static class PremiumContractsRegistration
{
    internal static ContractRegistry BuiltIn { get; } = new([
        OverEquipmentContract.Definition,
        ExpertSkillContract.Definition,
        LetheContract.Definition,
        GrowthContract.Definition,
        CrystalContract.Definition,
        FreeGoldCardContract.Definition,
        DoublePotContract.Definition,
        QuestHelperContract.Definition,
        DungeonBuffContract.Definition,
        AutoHpMpRecoveryContract.Definition,
        FreeWeaknessRecoveryContract.Definition,
        AutoRepairContract.Definition,
        FastPotContract.Definition,
    ]);

    internal static void Validate(ContractRegistry registry)
    {
        registry.ValidateServiceLayout();
        if (!registry.DisplayCounters.Select(x => x.Slot).SequenceEqual(new byte[] { 0, 1, 3, 5, 6 }))
            throw new InvalidOperationException("Unexpected A21 contract usage slots.");
        registry.RequireDisplay(FreeGoldCardContract.Use, FreeGoldCardContract.Counter, 1);
        registry.RequireDisplay(DoublePotContract.Use, DoublePotContract.Counter, 2);
        registry.RequireDisplay(DungeonBuffContract.Use, DungeonBuffContract.Counter, 1);
        registry.RequireDisplay(FreeWeaknessRecoveryContract.Use, FreeWeaknessRecoveryContract.Counter, 1);
        registry.RequireDisplay(AutoRepairContract.Use, AutoRepairContract.Counter, 1);
    }

    internal static void AddPremiumContracts(this IServiceCollection services)
    {
        services.AddPremiumContracts(BuiltIn);
    }

    internal static void AddPremiumContracts(this IServiceCollection services, ContractRegistry registry)
    {
        Validate(registry);
        services.AddSingleton(registry);
        foreach (var descriptor in registry.Contributions)
        {
            if (services.Any(x => x.ServiceType == descriptor.ServiceType && !x.IsKeyedService
                && x.ImplementationType == descriptor.ImplementationType))
                throw new InvalidOperationException($"Duplicate contract contribution {descriptor.ImplementationType}.");
            services.Add(descriptor);
        }
    }
}
