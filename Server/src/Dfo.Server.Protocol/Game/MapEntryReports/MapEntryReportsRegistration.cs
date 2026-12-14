using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.MapEntryReports;

/// <summary>What the MapEntryReports slice registers; called once from <see cref="Dfo.Server.Protocol.ProtocolModule"/>.</summary>
internal static class MapEntryReportsRegistration
{
    internal static IServiceCollection AddMapEntryReportsSlice(this IServiceCollection services)
    {
        services.AddGameCmdMessageDecoder<SecurityStatusDecoder>(ClientMessageType.GameSecurityStatus);
        services.AddGameCmdMessageEncoder<SecurityStatusAcknowledgement, SecurityStatusAcknowledgementEncoder>();

        services.AddProtocolCommandHandler<GameSecurityStatusCommand, bool, GameSecurityStatusCommandHandler>(
            new ProtocolCommandMessageBinding(ClientMessageType.GameSecurityStatus, typeof(SecurityStatusReport)));
        services.RegisterProtocolMessageHandler<SecurityStatusHandler, SecurityStatusReport, GameSecurityStatusCommand>(
            ClientMessageType.GameSecurityStatus);
        return services;
    }
}
