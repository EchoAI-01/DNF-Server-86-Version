using Dfo.Server.Abstractions.Timing;
using Microsoft.Extensions.DependencyInjection;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Telemetry.Ingress;

/// <summary>
/// Fallback session context resolver when the telemetry module is composed without the Application module.
/// </summary>
internal sealed class DefaultTelemetrySessionContextResolver([FromKeyedServices(InfrastructureTime.Key)] TimeProvider clock) : ITelemetrySessionContextResolver
{
    public TelemetrySessionResolution Resolve(NetworkConnectionContext connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return TelemetrySessionResolution.Accepted(new TelemetrySessionSnapshot(
            clock.GetUtcNow(),
            connection.ConnectionId,
            connection.ListenerPort,
            AccountId: null,
            CharacterId: null,
            SessionState: null));
    }
}
