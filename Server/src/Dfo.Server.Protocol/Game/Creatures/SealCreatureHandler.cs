using Dfo.Server.Abstractions.Creatures;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.Creatures;

internal sealed record GameSealCreatureCommand(NetworkDispatchContext Dispatch, SealCreatureRequest Input)
    : IProtocolCommand<CreatureSealOutcome>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

internal sealed class GameSealCreatureCommandHandler(
    ISelectedSessionDomainService sessions,
    ICreatureSealDomainService sealing,
    ICommandWorkUnits units,
    IGameCommandOutbox outbox,
    ILogger<GameSealCreatureCommandHandler> logger) : ICommandHandler<GameSealCreatureCommand, CreatureSealOutcome>
{
    private const int ResultSuccess = 0;
    private const int ResultInvalidTarget = 0x13;
    private const int ResultNoSpace = 0x3E8;
    private const int ResultLocked = 0x3E9;

    public async ValueTask<CreatureSealOutcome> HandleAsync(
        CommandExecutionContext context,
        GameSealCreatureCommand command,
        CancellationToken cancellationToken)
    {
        var request = command.Input;
        var connectionId = command.Dispatch.Connection.ConnectionId;
        var session = sessions.FindByConnection(connectionId);

        logger.LogInformation(
            "SealCreature request connection={ConnectionId} len={Length} valid={Valid} petSlot={PetSlot} creatureId={CreatureId} toolSlot={ToolSlot} raw={RawHex}",
            connectionId,
            request.RawBody.Length,
            request.IsValid,
            request.PetWireSlot,
            request.ExpectedCreatureItemId,
            request.ToolWireSlot,
            Convert.ToHexString(request.RawBody));

        CreatureSealOutcome outcome;
        if (session is null)
        {
            outcome = new(CreatureSealRejection.NoSession);
        }
        else if (!request.IsValid)
        {
            outcome = new(CreatureSealRejection.InvalidRequest);
        }
        else if (!TryMapSlots(request, out var toolSlot, out var creatureSlot, out var mappingRejection))
        {
            outcome = new(mappingRejection);
        }
        else
        {
            var writeResult = await units.WriteResultAsync(
                context,
                new("SealCreature", []),
                async (unit, token) =>
                {
                    try
                    {
                        var result = await sealing.SealAsync(
                            session,
                            toolSlot,
                            creatureSlot,
                            request.ExpectedCreatureItemId,
                            token).ConfigureAwait(false);
                        if (!result.Succeeded)
                            unit.RequireRollback();
                        return new WriteOutcome(result, null);
                    }
                    catch (Exception failure) when (failure is not OperationCanceledException
                        && !TransactionOutcomeUncertainException.Contains(failure))
                    {
                        unit.RequireRollback(failure);
                        return new WriteOutcome(null, failure);
                    }
                },
                cancellationToken).ConfigureAwait(false);

            outcome = writeResult switch
            {
                CommandWriteResult<WriteOutcome>.Returned { Value: { Failure: { } failure } } =>
                    LogFailure(connectionId, failure),
                CommandWriteResult<WriteOutcome>.Returned { Value: { Outcome: { } result } } => result,
                CommandWriteResult<WriteOutcome>.CommitRolledBack rollback =>
                    LogFailure(connectionId, rollback.Cause),
                _ => throw new InvalidOperationException("Creature sealing returned no write outcome."),
            };
        }

        if (!outcome.Succeeded || outcome.Receipt is not { } receipt)
        {
            logger.LogInformation(
                "SealCreature rejected connection={ConnectionId} rejection={Rejection}",
                connectionId,
                outcome.Rejection);
            await outbox.RegisterCmdAsync(connectionId, FailureResponse(outcome.Rejection, request), cancellationToken)
                .ConfigureAwait(false);
            return outcome;
        }

        if (!sessions.IsInWorld(session!))
            return outcome;

        var toolWire = A21InventoryLayout.ToGameSlot(receipt.ToolSlot);
        var petWire = A21InventoryLayout.ToGameSlot(receipt.CreatureSlot);
        var capsuleWire = A21InventoryLayout.ToGameSlot(receipt.CapsuleSlot);

        var frames = new List<IGameServerMessage>
        {
            new SealCreatureResponse(
                Accepted: true,
                Result: ResultSuccess,
                CapsuleWireSlot: checked((short)capsuleWire.Index),
                PetWireSlot: checked((short)petWire.Index),
                ToolWireSlot: checked((short)toolWire.Index),
                RemainingTools: receipt.RemainingTools),
        };

        var mainUpdates = new List<InventoryItemState>();
        if (toolWire.Space == InventoryContainerType.Main && toolWire.Index != capsuleWire.Index)
        {
            if (receipt.ToolAfter is { } remainingTool)
            {
                mainUpdates.Add(new InventoryItemState(null, toolWire.Index, remainingTool.ToCore()));
            }
            else
            {
                frames.Add(GameInventoryDelivery.ClearedSlotNotification(
                    InventoryContainerType.Main, toolWire.Index, receipt.PreparedAt));
            }
        }

        mainUpdates.Add(new InventoryItemState(null, capsuleWire.Index, receipt.CapsuleAfter.ToCore()));
        frames.Add(GameInventoryDelivery.Notification(new CommittedInventoryUpdateState(
            InventoryContainerType.Main,
            mainUpdates,
            receipt.PreparedAt)));
        frames.Add(GameInventoryDelivery.ClearedSlotNotification(
            InventoryContainerType.Pet, petWire.Index, receipt.PreparedAt));
        frames.Add(new CreatureListMessage(receipt.Pets));

        await outbox.RegisterExplicitAsync(
            connectionId,
            new GameExplicitMessageDelivery(frames, []),
            cancellationToken).ConfigureAwait(false);

        logger.LogInformation(
            "SealCreature committed connection={ConnectionId} tool={ToolId} remaining={Remaining} creature={CreatureId} capsule={CapsuleId} capsuleSlot={CapsuleWireSlot}",
            connectionId,
            receipt.ToolItemId,
            receipt.RemainingTools,
            receipt.CreatureItemId,
            receipt.CapsuleItemId,
            capsuleWire.Index);

        return outcome;
    }

    private static bool TryMapSlots(
        SealCreatureRequest request,
        out BusinessSlot toolSlot,
        out BusinessSlot creatureSlot,
        out CreatureSealRejection rejection)
    {
        toolSlot = default;
        creatureSlot = default;
        rejection = CreatureSealRejection.None;

        try
        {
            toolSlot = A21InventoryLayout.ToBusinessSlot(new GameSlot(InventoryContainerType.Main, request.ToolWireSlot));
        }
        catch (InventorySlotMappingException)
        {
            rejection = CreatureSealRejection.InvalidTool;
            return false;
        }

        try
        {
            creatureSlot = A21InventoryLayout.ToBusinessSlot(new GameSlot(InventoryContainerType.Pet, request.PetWireSlot));
        }
        catch (InventorySlotMappingException)
        {
            rejection = CreatureSealRejection.InvalidCreature;
            return false;
        }

        return true;
    }

    private static SealCreatureResponse FailureResponse(CreatureSealRejection rejection, SealCreatureRequest request) =>
        rejection switch
        {
            CreatureSealRejection.NoSpace => new(
                Accepted: true, Result: ResultNoSpace, PetWireSlot: request.PetWireSlot, ToolWireSlot: request.ToolWireSlot),
            CreatureSealRejection.Locked => new(
                Accepted: true, Result: ResultLocked, PetWireSlot: request.PetWireSlot, ToolWireSlot: request.ToolWireSlot),
            CreatureSealRejection.InvalidTool
                or CreatureSealRejection.InvalidCreature
                or CreatureSealRejection.EquippedCreature
                or CreatureSealRejection.Expired
                or CreatureSealRejection.UnsupportedCreature => new(
                    Accepted: true, Result: ResultInvalidTarget, PetWireSlot: request.PetWireSlot, ToolWireSlot: request.ToolWireSlot),
            _ => new(Accepted: false, ErrorCode: 1),
        };

    private CreatureSealOutcome LogFailure(NetworkConnectionId connectionId, Exception? failure)
    {
        logger.LogError(failure, "SealCreature storage failure for {ConnectionId}", connectionId);
        return new(CreatureSealRejection.InvalidRequest);
    }

    private sealed record WriteOutcome(CreatureSealOutcome? Outcome, Exception? Failure);
}

internal sealed class SealCreatureHandler(ICommandBus commands)
    : ClientMessageHandler<SealCreatureRequest>, IProtocolCommandMessageHandler<GameSealCreatureCommand>
{
    protected override async ValueTask HandleMessageAsync(
        NetworkDispatchContext context,
        SealCreatureRequest message,
        CancellationToken ct) =>
        _ = await commands.SendAsync(new GameSealCreatureCommand(context, message), ct).ConfigureAwait(false);
}
