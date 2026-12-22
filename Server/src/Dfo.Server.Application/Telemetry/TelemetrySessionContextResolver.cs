using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Abstractions.Timing;
using Dfo.Server.Application.Authentication;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Application.Telemetry;

/// <summary>
/// Captures a read-only attribution snapshot for a connection at telemetry ingress without entering
/// the gameplay executor or mutating any gameplay state.
/// </summary>
internal sealed class TelemetrySessionContextResolver(
    IOnlineUserQueryDomainService onlineUsers,
    SelectedSessionSafety sessionSafety,
    LoginSessionRegistry loginSessions,
    [FromKeyedServices(InfrastructureTime.Key)] TimeProvider clock) : ITelemetrySessionContextResolver
{
    public TelemetrySessionResolution Resolve(NetworkConnectionContext connection)
    {
        ArgumentNullException.ThrowIfNull(connection);

        if (sessionSafety.IsBlocked(connection))
        {
            return TelemetrySessionResolution.Blocked;
        }

        if (loginSessions.IsSuperseded(connection.ConnectionId))
        {
            return TelemetrySessionResolution.Superseded;
        }

        var receivedAtUtc = clock.GetUtcNow();
        if (onlineUsers.TryGetByConnection(connection.ConnectionId, out var onlineUser) && onlineUser is not null)
        {
            return TelemetrySessionResolution.Accepted(new TelemetrySessionSnapshot(
                receivedAtUtc,
                connection.ConnectionId,
                connection.ListenerPort,
                onlineUser.AccountId,
                onlineUser.CurrentCharacterId,
                onlineUser.State));
        }

        return TelemetrySessionResolution.Accepted(new TelemetrySessionSnapshot(
            receivedAtUtc,
            connection.ConnectionId,
            connection.ListenerPort,
            AccountId: null,
            CharacterId: null,
            SessionState: null));
    }
}
