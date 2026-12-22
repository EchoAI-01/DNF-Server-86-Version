
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Dfo.Server.Abstractions.Timing;

/// <summary>Real time for process infrastructure and externally shared lifetimes.</summary>
public static class InfrastructureTime
{
    public const string Key = "infrastructure-time";

    public static void AddInfrastructureTime(this IServiceCollection services) =>
        services.TryAddKeyedSingleton<TimeProvider>(Key, TimeProvider.System);
}
