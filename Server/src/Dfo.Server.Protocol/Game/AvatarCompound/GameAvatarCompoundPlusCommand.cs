using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.AvatarCompound;

public sealed record GameAvatarCompoundPlusCommand(NetworkDispatchContext Dispatch, AvatarCompoundPlusRequest Input)
    : IProtocolCommand<AvatarCompoundResult>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class GameAvatarCompoundPlusCommandHandler(ISelectedSessionDomainService sessions,
    IAvatarCompoundPlusDomainService avatars, ICommandWorkUnits units, ICommandProjections projections,
    IGameCommandOutbox outbox, ILogger<GameAvatarCompoundPlusCommandHandler> logger)
    : ICommandHandler<GameAvatarCompoundPlusCommand, AvatarCompoundResult>
{
    public async ValueTask<AvatarCompoundResult> HandleAsync(CommandExecutionContext context, GameAvatarCompoundPlusCommand command,
        CancellationToken ct)
    {
        var connection = command.Dispatch.Connection.ConnectionId;
        var input = command.Input.Input;
        if (context.Request is not CommandRequestContext.ProtocolEffectSelected selected
            || sessions.FindByConnection(connection) is not { } session || selected.Recipient.Session != session)
            return await Reject(AvatarCompoundRejection.NoSession, rejectedSession: null, diagnostic: new(null, null, null, "NoSelectedSession")).ConfigureAwait(false);
        if (input is null)
            return await Reject(AvatarCompoundRejection.InvalidRequest, session, new(null, null, null, "MalformedPayload")).ConfigureAwait(false);

        var settlement = await units.WriteResultAsync(context,
            new("AvatarCompoundPlus", [selected.Recipient], CommandWorkUnitKind.MainSettlement),
            async (unit, token) =>
            {
                try
                {
                    return await avatars.CompoundPlusAsync(session, input, unit.Footprint, token).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is not OperationCanceledException
                    && !TransactionOutcomeUncertainException.Contains(failure))
                {
                    unit.RequireRollback(failure);
                    logger.LogError(failure, "Bind Plus failed for character {Character}", session.CharacterId);
                    return new AvatarCompoundResult(AvatarCompoundRejection.StorageFailure)
                    {
                        Diagnostic = new(null, null, null, "StorageException"),
                    };
                }
            }, ct).ConfigureAwait(false);

        if (settlement is CommandWriteResult<AvatarCompoundResult>.CommitRolledBack rollback)
        {
            logger.LogError(rollback.Cause, "Bind Plus commit rolled back for character {Character}", session.CharacterId);
            return await Reject(AvatarCompoundRejection.StorageFailure, session, new(null, null, null, "CommitRolledBack")).ConfigureAwait(false);
        }
        if (settlement is not CommandWriteResult<AvatarCompoundResult>.Returned returned)
            throw new InvalidOperationException("Bind Plus returned no outcome.");
        var result = returned.Value;
        if (result.Receipt is not { } receipt)
            return await Reject(result.Rejection, session, result.Diagnostic).ConfigureAwait(false);
        await projections.ProjectAsync(new NotificationAudience.TheseCharacters([session.CharacterId]),
            new AvatarCompoundPlusCompleted(receipt), ct).ConfigureAwait(false);
        logger.LogInformation(
            "Bind Plus character={Character} job={Job} level={Level} converter={ConverterId} target={ItemId} option={Ability}",
            session.CharacterId, result.Diagnostic?.Job, result.Diagnostic?.Level, result.Diagnostic?.ConverterId,
            input.TargetItemId, input.Ability);
        return result;

        async ValueTask<AvatarCompoundResult> Reject(AvatarCompoundRejection reason,
            SelectedSessionIdentity? rejectedSession, AvatarCompoundDiagnostic? diagnostic = null)
        {
            var logLevel = reason is AvatarCompoundRejection.NoSession
                or AvatarCompoundRejection.InvalidRequest
                or AvatarCompoundRejection.StorageFailure
                ? LogLevel.Warning : LogLevel.Information;
            logger.Log(logLevel,
                "Bind Plus rejected connection={Connection} character={Character} job={Job} level={Level} converter={ConverterId} materialSlot={MaterialSlot} target={TargetItemId} option={Ability} reason={Reason} detail={Detail}",
                connection, rejectedSession?.CharacterId, diagnostic?.Job, diagnostic?.Level, diagnostic?.ConverterId,
                input?.Material, input?.TargetItemId, input?.Ability, reason, diagnostic?.Detail);
            await outbox.RegisterCmdAsync(connection, new AvatarCompoundPlusResponse(null), ct).ConfigureAwait(false);
            return new(reason) { Diagnostic = diagnostic };
        }
    }
}
