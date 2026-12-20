using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.SaveQuestNotify;

public sealed class SaveQuestNotifyHandler(ICommandBus commands)
    : ClientMessageHandler<SaveQuestNotifyRequest>,
      IProtocolCommandMessageHandler<GameSaveQuestNotifyCommand>
{
    protected override async ValueTask HandleMessageAsync(
        NetworkDispatchContext context,
        SaveQuestNotifyRequest message,
        CancellationToken cancellationToken) =>
        _ = await commands.SendAsync(new GameSaveQuestNotifyCommand(context, message), cancellationToken)
            .ConfigureAwait(false);
}
