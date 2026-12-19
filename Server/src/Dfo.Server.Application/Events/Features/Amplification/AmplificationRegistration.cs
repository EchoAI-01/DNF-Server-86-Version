using System.Collections.Immutable;
using Dfo.Server.Abstractions.Benefits;
using Dfo.Server.Abstractions.Events;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Events;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.World;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dfo.Server.Application.Events.Features.Amplification;

internal static class AmplificationRegistration
{
    internal static IServiceCollection AddAmplification(this IServiceCollection services)
    {
        services.AddManagedEvent<AmplificationEvent>();
        services.TryAddSingleton<AmplificationRuleService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IGameplayBenefitSource<SelectedSessionIdentity>, AmplificationBenefits>());
        return services;
    }
}

internal sealed class AmplificationBenefits(IEventPersistence store, AmplificationRuleService rules)
    : IGameplayBenefitSource<SelectedSessionIdentity>
{
    public async ValueTask<GameplayBenefitBatch> DescribeAsync(SelectedSessionIdentity session, DateTimeOffset at, CancellationToken ct)
    {
        var definition = AmplificationEvent.Definition;
        var scope = GameplayBenefitScope.For(session.CharacterId);
        var configuration = await store.ConfigurationAsync(definition.EventId, ct).ConfigureAwait(false);
        return new(definition.TypeKey, scope, rules.ActiveBenefits(configuration, at));
    }
}

internal sealed class AmplificationRuleService(IEventPeriodRuleService periods)
{
    public ImmutableArray<GameplayBenefit> ActiveBenefits(EventConfiguration? configuration, DateTimeOffset at)
    {
        if (configuration is null || !periods.IsActive(configuration, at)) return [];
        var (bonus, protection) = AmplificationEvent.Read(configuration.Parameters);
        var effects = ImmutableArray.CreateBuilder<IGameplayBenefitEffect>();
        if (bonus > 0)
            effects.Add(new EquipmentReinforcementChanceBenefit(bonus * 1000) { Kind = EquipmentUpgradeKind.Amplification });
        if (protection > 0)
            effects.Add(new EquipmentFailureProtectionBenefit(EquipmentUpgradeKind.Amplification, protection));
        return effects.Count == 0 ? [] :
            [new("amplification", configuration.Title, 0, effects.ToImmutable(), configuration.StartsAt, configuration.EndsAt)];
    }
}
