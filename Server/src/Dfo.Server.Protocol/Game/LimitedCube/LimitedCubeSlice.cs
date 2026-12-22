using System.Buffers.Binary;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Effects;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Notifications;
using Dfo.Server.Abstractions.OnlineUsers;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Data.Game;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.StateSynchronization;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.LimitedCube;

/// <summary>CMD 0x0152 USE_LIMIT_CUBE: target main-bag slot/id and the cube's main-bag slot.</summary>
public sealed record LimitedCubeRequest(
    GameMessageMetadata Metadata, short TargetSlot, int TargetItemId, short CubeSlot)
    : IEffectSettlementRequest
{
    public ClientMessageType MessageType => ClientMessageType.GameUseLimitCube;
    public ReplayProjectionNeeds MinimumReplayNeeds => ReplayProjectionNeeds.Inventory;
}

public sealed record LimitedCubeResponse(
    bool Success, byte ErrorCode = 0, int ResultItemId = 0, short ResultValue = 0,
    bool ResultIsEquipment = false) : IGameCmdMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameUseLimitCube;
}

internal sealed class LimitedCubeDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body)
    {
        if (body.Length < 8) return new LimitedCubeRequest(metadata, -1, 0, -1);
        return new LimitedCubeRequest(metadata,
            BinaryPrimitives.ReadInt16LittleEndian(body),
            BinaryPrimitives.ReadInt32LittleEndian(body[2..]),
            BinaryPrimitives.ReadInt16LittleEndian(body[6..]));
    }
}

internal static class LimitedCubePayloadCodec
{
    public static byte[] Encode(LimitedCubeResponse message)
    {
        if (!message.Success) return [0, message.ErrorCode];
        var body = new byte[8];
        body[0] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(1), message.ResultItemId);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(5), message.ResultValue);
        body[7] = message.ResultIsEquipment ? (byte)1 : (byte)0;
        return body;
    }
}

internal sealed class LimitedCubeEncoder : GameCmdMessageEncoder<LimitedCubeResponse>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(LimitedCubeResponse message) =>
        OnePayload(message, LimitedCubePayloadCodec.Encode(message));
}

public sealed record GameUseLimitCubeCommand(NetworkDispatchContext Dispatch, LimitedCubeRequest Input)
    : IProtocolCommand<LimitedCubeResult>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class GameUseLimitCubeCommandHandler(
    IOnlineUserQueryDomainService onlineUsers,
    ISelectedSessionDomainService sessions,
    ILimitedCubeDomainService cubes,
    ICommandWorkUnits units, ICommandProjections projections,
    IGameCommandOutbox outbox, ILogger<GameUseLimitCubeCommandHandler> logger)
    : ICommandHandler<GameUseLimitCubeCommand, LimitedCubeResult>
{
    public async ValueTask<LimitedCubeResult> HandleAsync(CommandExecutionContext context,
        GameUseLimitCubeCommand command, CancellationToken ct)
    {
        var requestContext = context.Request ?? throw new InvalidOperationException("Limit cube requires its explicit request.");
        var request = command.Input;
        var session = sessions.FindByConnection(command.Dispatch.Connection.ConnectionId);
        if (session is null || requestContext is CommandRequestContext.ProtocolEffectRejected
            || request.TargetSlot < 0 || request.CubeSlot < 0 || request.TargetSlot == request.CubeSlot
            || !onlineUsers.TryGetByConnection(command.Dispatch.Connection.ConnectionId, out var online)
            || online is null)
        {
            await Refuse(command.Dispatch, ct).ConfigureAwait(false);
            return new(LimitedCubeRejection.InvalidRequest);
        }

        BusinessSlot target;
        BusinessSlot cube;
        try
        {
            target = A21InventoryLayout.ToBusinessSlot(new(InventoryContainerType.Main, request.TargetSlot));
            cube = A21InventoryLayout.ToBusinessSlot(new(InventoryContainerType.Main, request.CubeSlot));
        }
        catch (InventorySlotMappingException)
        {
            await Refuse(command.Dispatch, ct).ConfigureAwait(false);
            return new(LimitedCubeRejection.InvalidRequest);
        }
        if (requestContext is not CommandRequestContext.ProtocolEffectSelected selected || session != selected.Recipient.Session)
            throw new InvalidOperationException("Limit cube requires its originally selected actor.");

        var result = await units.WriteAsync(context,
            new("limited-cube", [selected.Recipient], CommandWorkUnitKind.MainSettlement),
            (unit, token) => cubes.UseAsync(session, cube, target, request.TargetItemId, unit.Footprint, token), ct)
            .ConfigureAwait(false);
        if (result.Receipt is not { } receipt)
        {
            logger.LogInformation("USE_LIMIT_CUBE refused character={Character} cube={Cube} target={Target} reason={Reason}",
                session.CharacterId.Value, cube, target, result.Rejection);
            await Refuse(command.Dispatch, ct, ErrorCode(result.Rejection)).ConfigureAwait(false);
            return result;
        }

        await projections.ProjectAsync(new NotificationAudience.TheseCharacters([receipt.Session.CharacterId]),
            new LimitedCubeCompleted(receipt, new LimitedCubeResponse(true,
                ResultItemId: receipt.ResultItemId,
                ResultValue: checked((short)receipt.Target.Count),
                ResultIsEquipment: receipt.Target.Type.HasFlag(ItemTraits.Equipment))), ct).ConfigureAwait(false);
        return result;
    }

    private static byte ErrorCode(LimitedCubeRejection rejection) => rejection switch
    {
        LimitedCubeRejection.MaterialUnavailable => 0x11,
        LimitedCubeRejection.UnsupportedContent => 0x17,
        _ => 0x13,
    };

    private ValueTask Refuse(NetworkDispatchContext context, CancellationToken ct, byte errorCode = 0x13) =>
        outbox.RegisterCmdAsync(context.Connection.ConnectionId,
            new LimitedCubeResponse(false, errorCode), ct);
}

public sealed record LimitedCubeCompleted(LimitedCubeReceipt Receipt, LimitedCubeResponse Response)
    : INotification<LimitedCubeCompleted>;

public sealed class LimitedCubeCompletedHandler(
    ISelectedSessionDomainService sessions,
    ICharacterInventoryEntryDomainService characterInventories,
    IAccountInventoryEntryDomainService accountInventories)
    : INotificationHandler<LimitedCubeCompleted>
{
    public async ValueTask<IReadOnlyList<IServerNetworkMessage>> ComposeAsync(
        NotificationRecipient recipient, LimitedCubeCompleted notification, CancellationToken ct)
    {
        var receipt = notification.Receipt;
        if (recipient.CharacterId != receipt.Session.CharacterId
            || recipient.ConnectionId != receipt.Session.ConnectionId
            || !sessions.IsInWorld(receipt.Session))
            return [];

        var character = await characterInventories.ReadCurrentAsync(receipt.Session.AccountId,
            receipt.Session.CharacterId, ct).ConfigureAwait(false);
        var account = await accountInventories.LoadAsync(receipt.Session.AccountId,
            receipt.Session.CharacterId, ct).ConfigureAwait(false);
        var messages = new List<IServerNetworkMessage>();
        if (character.Containers.SingleOrDefault(container => container.ContainerType == InventoryContainerType.Main) is { } main)
            messages.Add(new InventoryFullSnapshotMessage(main, character, account, receipt.PreparedAt));
        messages.Add(notification.Response);
        return messages;
    }
}

public sealed class LimitedCubeHandler(ICommandBus commands)
    : ClientMessageHandler<LimitedCubeRequest>,
        Dfo.Server.Application.Dispatching.IProtocolCommandMessageHandler<GameUseLimitCubeCommand>
{
    protected override async ValueTask HandleMessageAsync(NetworkDispatchContext context,
        LimitedCubeRequest message, CancellationToken ct) =>
        _ = await commands.SendAsync(new GameUseLimitCubeCommand(context, message), ct).ConfigureAwait(false);
}
