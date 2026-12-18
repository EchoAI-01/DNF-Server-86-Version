using System.Buffers.Binary;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.Transactions;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.ImageCommunication;

internal sealed record ImageCommunicationUseRequest(GameMessageMetadata Metadata, bool ValidBody) : IClientNetworkMessage
{
    public ClientMessageType MessageType => ClientMessageType.GameImageCommunicationUse;
}

internal sealed class ImageCommunicationUseDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body) =>
        new ImageCommunicationUseRequest(metadata, body.Length == 0);
}

internal sealed record ImageCommunicationUseReply(byte ErrorCode = 0, int ChargeGold = 0, int RemainingGold = 0)
    : IGameCmdMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameImageCommunicationUse;
}

internal sealed class ImageCommunicationUseReplyEncoder : GameCmdMessageEncoder<ImageCommunicationUseReply>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(ImageCommunicationUseReply message)
    {
        if (message.ErrorCode != 0)
            return OnePayload(message, new byte[] { 0, message.ErrorCode });

        // A21 RVA 0x00D1D770 reads two u32 values after the CMD ok=1 envelope:
        // first is discarded (70 server sends chargeGold), second is passed to inventory->SetGold(remainingGold, 1).
        var body = new byte[9];
        body[0] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(1, 4), checked((uint)message.ChargeGold));
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5, 4), checked((uint)message.RemainingGold));
        return OnePayload(message, body);
    }
}

internal sealed record GameImageCommunicationUseCommand(
    NetworkDispatchContext Dispatch, ImageCommunicationUseRequest Input) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

internal sealed class ImageCommunicationUseHandler(ICommandBus commands)
    : ClientMessageHandler<ImageCommunicationUseRequest>,
      IProtocolCommandMessageHandler<GameImageCommunicationUseCommand>
{
    protected override async ValueTask HandleMessageAsync(
        NetworkDispatchContext context, ImageCommunicationUseRequest message, CancellationToken ct) =>
        _ = await commands.SendAsync(new GameImageCommunicationUseCommand(context, message), ct).ConfigureAwait(false);
}

internal sealed class GameImageCommunicationUseCommandHandler(
    ISelectedSessionDomainService sessions,
    IImageCommunicationDomainService imageCommunication,
    ICommandWorkUnits units,
    IGameCommandOutbox outbox,
    ILogger<GameImageCommunicationUseCommandHandler> logger)
    : ICommandHandler<GameImageCommunicationUseCommand, bool>
{
    private const byte GenericRefusalCode = 0x04;
    private const byte InsufficientGoldCode = 0x0A;

    public async ValueTask<bool> HandleAsync(
        CommandExecutionContext context, GameImageCommunicationUseCommand command, CancellationToken ct)
    {
        var connection = command.Dispatch.Connection;
        var input = command.Input;
        if (!input.ValidBody || GameRequestFreshness.IsStale(input.Metadata)
            || !sessions.TryGetInWorld(connection.ConnectionId, out var actor))
            return await RejectAsync(GenericRefusalCode).ConfigureAwait(false);

        var recipient = new SelectedSessionRecipient(actor, connection, input.Metadata);
        var outcome = await units.WriteResultAsync(context, new("image-communication-use", [recipient]),
            async (unit, token) =>
            {
                try
                {
                    return await imageCommunication.UseAsync(actor, token).ConfigureAwait(false);
                }
                catch (Exception failure) when (failure is not OperationCanceledException
                    && !TransactionOutcomeUncertainException.Contains(failure))
                {
                    unit.RequireRollback(failure);
                    logger.LogWarning(failure,
                        "Image communication use rolled back for character {Character}", actor.CharacterId.Value);
                    return new ImageCommunicationUseResult(ImageCommunicationUseStatus.NotAllowed);
                }
            }, ct).ConfigureAwait(false);

        if (outcome is CommandWriteResult<ImageCommunicationUseResult>.CommitRolledBack rollback)
        {
            logger.LogWarning(rollback.Cause,
                "Image communication use commit rolled back for character {Character}", actor.CharacterId.Value);
            return await RejectAsync(GenericRefusalCode).ConfigureAwait(false);
        }

        var result = ((CommandWriteResult<ImageCommunicationUseResult>.Returned)outcome).Value;
        if (result.Status == ImageCommunicationUseStatus.InsufficientGold)
            return await RejectAsync(InsufficientGoldCode).ConfigureAwait(false);
        if (result.Status != ImageCommunicationUseStatus.Used)
            return await RejectAsync(GenericRefusalCode).ConfigureAwait(false);

        logger.LogInformation(
            "Image communication used {Connection} character={Character}: charge={Charge} remainingGold={Gold}",
            connection.ConnectionId, actor.CharacterId.Value, result.ChargeGold, result.RemainingGold);
        await outbox.RegisterCmdAsync(connection.ConnectionId,
            new ImageCommunicationUseReply(0, result.ChargeGold, result.RemainingGold), ct).ConfigureAwait(false);
        return true;

        async ValueTask<bool> RejectAsync(byte errorCode)
        {
            await outbox.RegisterCmdAsync(connection.ConnectionId,
                new ImageCommunicationUseReply(errorCode), ct).ConfigureAwait(false);
            return false;
        }
    }
}

internal static class ImageCommunicationRegistration
{
    internal static void AddImageCommunicationSlice(this IServiceCollection services)
    {
        const ClientMessageType type = ClientMessageType.GameImageCommunicationUse;
        services.AddProtocolCommandHandler<GameImageCommunicationUseCommand, bool, GameImageCommunicationUseCommandHandler>(
            new ProtocolCommandMessageBinding(type, typeof(ImageCommunicationUseRequest)));
        services.AddGameCmdMessageDecoder<ImageCommunicationUseDecoder>(type);
        services.RegisterProtocolMessageHandler<ImageCommunicationUseHandler, ImageCommunicationUseRequest, GameImageCommunicationUseCommand>(type);
        services.AddGameCmdMessageEncoder<ImageCommunicationUseReply, ImageCommunicationUseReplyEncoder>();
    }
}
