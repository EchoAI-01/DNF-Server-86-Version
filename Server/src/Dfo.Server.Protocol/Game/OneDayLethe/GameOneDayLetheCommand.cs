using Dfo.Server.Abstractions.Accounts;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.OneDayLethe;

public sealed record GameOneDayLetheCommand(NetworkDispatchContext Dispatch, OneDayLetheRequest Input)
    : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class GameOneDayLetheCommandHandler(
    ISelectedSessionDomainService sessions,
    IOnlineUserQueryDomainService users,
    ILetheContractDomainService lethe,
    ICommandWorkUnits units,
    IGameCommandOutbox outbox,
    ILogger<GameOneDayLetheCommandHandler> logger) : ICommandHandler<GameOneDayLetheCommand, bool>
{
    private const byte TownPveOnlyErrorCode = 1;
    private const byte NotContractUserErrorCode = 3;

    public async ValueTask<bool> HandleAsync(
        CommandExecutionContext context, GameOneDayLetheCommand command, CancellationToken ct)
    {
        var message = command.Input;
        var connection = command.Dispatch.Connection;
        var session = sessions.FindByConnection(connection.ConnectionId);
        LetheContractResetResult result;

        if (session is null || !users.TryGetByConnection(connection.ConnectionId, out var user) || user is null)
        {
            result = new(LetheContractResetRejection.NoSession);
        }
        else
        {
            result = await units.WriteAsync(
                context,
                new("OneDayLethe", [new(session, connection, message.Metadata)]),
                async (_, token) => await lethe.ResetActiveBuildAsync(session, message.Action, token).ConfigureAwait(false),
                ct).ConfigureAwait(false);
        }

        if (session is not null && !sessions.IsInWorld(session))
            return true;

        if (result.Rejection == LetheContractResetRejection.None)
        {
            if (!result.CapturedPages.IsDefaultOrEmpty)
            {
                foreach (var page in result.CapturedPages)
                {
                    await outbox.RegisterNotiAsync(
                        connection.ConnectionId,
                        new OneDayLetheInitNotification(OneDayLetheInitKind.SnapshotSaved, checked((byte)(page + 1))),
                        ct).ConfigureAwait(false);
                }
            }

            if (result.Skills is { } skills)
            {
                await outbox.RegisterNotiAsync(
                    connection.ConnectionId,
                    new SkillStateMessage(skills),
                    ct).ConfigureAwait(false);
            }

            await outbox.RegisterCmdAsync(connection.ConnectionId, new OneDayLetheResponse(true), ct)
                .ConfigureAwait(false);
            logger.LogInformation("Lethe contract skill reset succeeded character={CharacterId}", session!.CharacterId.Value);
            return true;
        }

        if (result.ExpiredRestored)
        {
            await outbox.RegisterNotiAsync(
                connection.ConnectionId,
                new PremiumGrantedMessage(new((int)PremiumServiceType.LetheContract, 0), result.PreparedAt),
                ct).ConfigureAwait(false);
            if (result.Skills is { } restoredSkills)
            {
                await outbox.RegisterNotiAsync(
                    connection.ConnectionId,
                    new SkillStateMessage(restoredSkills),
                    ct).ConfigureAwait(false);
            }
            await outbox.RegisterNotiAsync(
                connection.ConnectionId,
                new OneDayLetheInitNotification(OneDayLetheInitKind.Expired, 0),
                ct).ConfigureAwait(false);
        }

        var errorCode = result.Rejection == LetheContractResetRejection.TownPveOnly
            ? TownPveOnlyErrorCode
            : NotContractUserErrorCode;
        await outbox.RegisterCmdAsync(connection.ConnectionId, new OneDayLetheResponse(false, errorCode), ct)
            .ConfigureAwait(false);
        logger.LogInformation("Lethe contract skill reset refused connection={ConnectionId} reason={Reason} error={ErrorCode}",
            connection.ConnectionId, result.Rejection, errorCode);
        return true;
    }
}
