using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.TimedEntrance;

public sealed class TimerModifyInfoHandler(ICommandBus commands)
    : ClientMessageHandler<TimerModifyInfoRequest>, IProtocolCommandMessageHandler<GameTimerModifyInfoCommand>
{
    protected override async ValueTask HandleMessageAsync(
        NetworkDispatchContext context, TimerModifyInfoRequest message, CancellationToken cancellationToken) =>
        _ = await commands.SendAsync(new GameTimerModifyInfoCommand(context, message), cancellationToken).ConfigureAwait(false);
}
