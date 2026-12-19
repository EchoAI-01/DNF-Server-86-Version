using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Application.World;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.TimedEntrance;

/// <summary>What the TimedEntrance slice registers; called once from <see cref="Dfo.Server.Protocol.ProtocolModule"/>.</summary>
internal static class TimedEntranceRegistration
{
    internal static IServiceCollection AddTimedEntranceSlice(this IServiceCollection services)
    {
        services.AddGameCmdMessageDecoder<TimerModifyInfoDecoder>(ClientMessageType.GameTimerModifyInfo);
        services.AddProtocolCommandHandler<GameTimerModifyInfoCommand, bool, GameTimerModifyInfoCommandHandler>(
            new ProtocolCommandMessageBinding(ClientMessageType.GameTimerModifyInfo, typeof(TimerModifyInfoRequest)));
        services.RegisterProtocolMessageHandler<TimerModifyInfoHandler, TimerModifyInfoRequest, GameTimerModifyInfoCommand>(
            ClientMessageType.GameTimerModifyInfo);
        services.AddDungeonDeadlineSource<TimedEntranceDeadlineSource>();
        services.AddInternalCommandHandler<ScanTimedEntrancesCommand, IReadOnlyList<TimedEntranceDeadline>, TimedEntranceDeadlineCommandHandler>();
        services.AddInternalCommandHandler<ExpireTimedEntranceCommand, bool, TimedEntranceDeadlineCommandHandler>();
        return services;
    }
}
