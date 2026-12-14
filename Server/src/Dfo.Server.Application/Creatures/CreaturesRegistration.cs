using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Characters;
using Dfo.Server.Application.Creatures;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Inventory;
using Dfo.Server.Application.Sessions;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Application.Sessions.Lifecycle;

namespace Dfo.Server.Application.Creatures;

/// <summary>What the Creatures domain registers; called once from <see cref="Dfo.Server.Application.ApplicationModule"/>.</summary>
internal static class CreaturesRegistration
{
    private static readonly int[] SealCapsulePurchaseGroups = [70052];

    internal static IServiceCollection AddCreatures(this IServiceCollection services)
    {
        services.TryAddSingleton<ICreatureRuleService, CreatureRuleService>();
        services.TryAddSingleton<ICreatureSealRuleService, CreatureSealRuleService>();
        services.TryAddSingleton<ICreatureDomainService, CreatureDomainService>();
        services.TryAddSingleton<ICreatureNamingDomainService, CreatureNamingDomainService>();
        services.TryAddSingleton<ICreatureSealDomainService, CreatureSealDomainService>();
        services.TryAddSingleton<CreatureRuntimeDomainService>();
        services.TryAddSingleton<ICreatureRuntimeDomainService>(provider => provider.GetRequiredService<CreatureRuntimeDomainService>());
        services.TryAddSingleton<ICreatureInstanceDomainService>(provider => provider.GetRequiredService<CreatureRuntimeDomainService>());
        services.AddSessionDepartureParticipant<CreatureDepartureParticipant>();
        services.AddCeraShopPurchaseGroupParticipant(nameof(CreatureSealDomainService), SealCapsulePurchaseGroups,
            product => (product.EventTag == 0 && product.Count == 1 && !product.IsService, null));
        return services;
    }
}
