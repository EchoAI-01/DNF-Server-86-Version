using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Application.Notifications;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.LimitedCube;

internal static class LimitedCubeRegistration
{
    internal static IServiceCollection AddLimitedCubeSlice(this IServiceCollection services)
    {
        services.AddGameCmdMessageDecoder<LimitedCubeDecoder>(ClientMessageType.GameUseLimitCube);
        services.AddGameCmdMessageEncoder<LimitedCubeResponse, LimitedCubeEncoder>();
        services.AddProtocolCommandHandler<GameUseLimitCubeCommand, LimitedCubeResult, GameUseLimitCubeCommandHandler>(
            new[] { CommandRegistrationExit.CommittedReplayCurrentStateBatch },
            new ProtocolCommandMessageBinding(ClientMessageType.GameUseLimitCube, typeof(LimitedCubeRequest)));
        services.AddNotificationHandler<LimitedCubeCompleted, LimitedCubeCompletedHandler>();
        services.RegisterProtocolMessageHandler<LimitedCubeHandler, LimitedCubeRequest, GameUseLimitCubeCommand>(
            ClientMessageType.GameUseLimitCube);
        return services;
    }
}
