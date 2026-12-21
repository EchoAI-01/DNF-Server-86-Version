using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.Logging;
using Dfo.Server.Application.Commands;

namespace Dfo.Server.Protocol.Game.StoryPause;

public sealed record GameStoryPauseCommand(NetworkDispatchContext Dispatch, StoryPauseRequest Input) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class GameStoryPauseCommandHandler(
    ISelectedSessionDomainService selectedSessions,
    IGameCommandOutbox sender,
    IAntonRaidDomainService raids,
    IAntonRaidRewardSettlementDomainService settlements,
    TimeProvider clock,
    ILogger<StoryPauseHandler> logger) : ICommandHandler<GameStoryPauseCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext execution,
        GameStoryPauseCommand command, CancellationToken cancellationToken)
    {
        var context = command.Dispatch; var message = command.Input;
        var session = selectedSessions.FindByConnection(context.Connection.ConnectionId);
        if (session is null)
        {
            logger.LogWarning(
                "Story pause {ConnectionId}: no published session, ignoring pause={Pause} type={Type}",
                context.Connection.ConnectionId,
                message.PauseFlag,
                message.RequestType);
            return false;
        }

        logger.LogInformation(
            "Story pause {ConnectionId} user={WireUserId}: pause={Pause} type={Type}",
            context.Connection.ConnectionId,
            session.WireUserId,
            message.PauseFlag,
            message.RequestType);

        await sender.RegisterExplicitAsync(
            context.Connection.ConnectionId,
            new GameExplicitMessageDelivery(
                [new StoryPauseNotification(session.WireUserId, message.PauseFlag, message.RequestType)],
                []),
            cancellationToken).ConfigureAwait(false);
        if (message is { RequestType: 1, PauseFlag: 0 or 1 } && raids.SettlementOf(session) is { } phase)
            settlements.ObserveMovie(phase.Instance, phase.Phase, session.CharacterId,
                message.PauseFlag == 0 ? AntonRaidMovieEvent.WindowOpened : AntonRaidMovieEvent.WindowClosed,
                clock.GetUtcNow());
        return true;
    }
}
