using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.SelectCharacter.Entry;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.OneDayLethe;

/// <summary>C2S CMD 0x00D2 (ONEDAY_LETHE): single-byte action request (A21 RVA 0x01FCFEC0 writes 0x01).</summary>
public sealed record OneDayLetheRequest(GameMessageMetadata Metadata, byte Action) : IClientNetworkMessage
{
    public ClientMessageType MessageType => ClientMessageType.GameOneDayLethe;
}

internal sealed class OneDayLetheDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body) =>
        body.Length == 1
            ? new OneDayLetheRequest(metadata, body[0])
            : throw new InvalidDataException("Invalid A21 ONEDAY_LETHE body.");
}

/// <summary>S2C CMD 0x00D2 (ONEDAY_LETHE): 1-byte success [01] or 2-byte failure [00, errorCode].</summary>
public sealed record OneDayLetheResponse(bool Success, byte ErrorCode = 0) : IGameCmdMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameOneDayLethe;
}

internal sealed class OneDayLetheResponseEncoder : GameCmdMessageEncoder<OneDayLetheResponse>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(OneDayLetheResponse message) =>
        OnePayload(message, message.Success ? new byte[] { 1 } : new byte[] { 0, message.ErrorCode });
}

public sealed class OneDayLetheHandler(ICommandBus commands)
    : ClientMessageHandler<OneDayLetheRequest>, IProtocolCommandMessageHandler<GameOneDayLetheCommand>
{
    protected override async ValueTask HandleMessageAsync(
        NetworkDispatchContext context, OneDayLetheRequest message, CancellationToken ct) =>
        _ = await commands.SendAsync(new GameOneDayLetheCommand(context, message), ct).ConfigureAwait(false);
}

internal static class OneDayLetheRegistration
{
    internal static IServiceCollection AddOneDayLetheSlice(this IServiceCollection services)
    {
        services.AddSessionEntryParticipant<LetheContractEntryParticipant>();
        services.AddSessionEntryParticipant<LetheContractNoticeEntryParticipant>();
        services.AddGameCmdMessageDecoder<OneDayLetheDecoder>(ClientMessageType.GameOneDayLethe);
        services.AddGameCmdMessageEncoder<OneDayLetheResponse, OneDayLetheResponseEncoder>();
        services.AddProtocolCommandHandler<GameOneDayLetheCommand, bool, GameOneDayLetheCommandHandler>(
            new ProtocolCommandMessageBinding(ClientMessageType.GameOneDayLethe, typeof(OneDayLetheRequest)));
        services.RegisterProtocolMessageHandler<OneDayLetheHandler, OneDayLetheRequest, GameOneDayLetheCommand>(
            ClientMessageType.GameOneDayLethe);
        return services;
    }
}
