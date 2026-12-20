using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.SaveQuestNotify;

public sealed record GameSaveQuestNotifyCommand(
    NetworkDispatchContext Dispatch,
    SaveQuestNotifyRequest Input) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class GameSaveQuestNotifyCommandHandler(
    ISelectedSessionDomainService sessions,
    IQuestNotifySelectionDomainService notifySelections,
    ICommandWorkUnits units,
    ILogger<GameSaveQuestNotifyCommandHandler> logger)
    : ICommandHandler<GameSaveQuestNotifyCommand, bool>
{
    public async ValueTask<bool> HandleAsync(
        CommandExecutionContext execution,
        GameSaveQuestNotifyCommand command,
        CancellationToken cancellationToken)
    {
        var context = command.Dispatch;
        var message = command.Input;
        if (!sessions.TryGetInWorld(context.Connection.ConnectionId, out var session))
        {
            logger.LogWarning(
                "Save quest notify ignored {ConnectionId}: no character in world (count={Count})",
                context.Connection.ConnectionId, message.QuestIds.Count);
            return false;
        }

        var saved = await units.WriteAsync(
            execution,
            new("SaveQuestNotify", [new(session, context.Connection, message.Metadata)]),
            (_, token) => notifySelections.SaveAsync(
                session.AccountId, session.CharacterId, message.QuestIds, token),
            cancellationToken).ConfigureAwait(false);

        if (!saved)
        {
            logger.LogWarning(
                "Save quest notify rejected character={CharacterId} connection={ConnectionId} count={Count}",
                session.CharacterId.Value, context.Connection.ConnectionId, message.QuestIds.Count);
        }
        else
        {
            logger.LogInformation(
                "Save quest notify character={CharacterId} connection={ConnectionId} count={Count}",
                session.CharacterId.Value, context.Connection.ConnectionId, message.QuestIds.Count);
        }

        // Fire-and-forget upload: A21 registers no CMD 0x01FB response handler.
        return saved;
    }
}
