using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.MapEntryReports;

/// <summary>
/// CMD 0x0252 <c>SECURITY_STATUS</c>: eight bytes in the capture (<c>0F0000007F000001</c>).
/// </summary>
/// <remarks>
/// The static census reports "at least 12" for this type. The capture says eight, so the census
/// figure is wrong here -- a walked builder path that counted fields the real send does not write.
/// The sample wins: a decoder built to the census would reject every real frame.
/// <para>
/// Unlike the one-way map-entry reports (<c>0x003F CERA</c>, <c>0x02B3 STATICS_RUNTIME_TING</c>)
/// which were migrated into <c>Dfo.Server.Telemetry</c>, <c>SECURITY_STATUS</c> stays in the
/// gameplay protocol slice because A21 expects a six-byte zero acknowledgement on the wire.
/// </para>
/// </remarks>
public sealed record SecurityStatusReport(
    GameMessageMetadata Metadata,
    byte[] Body) : IClientNetworkMessage
{
    public ClientMessageType MessageType => ClientMessageType.GameSecurityStatus;
}

internal sealed class SecurityStatusDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage? Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body)
    {
        if (body.Length < 8)
        {
            throw new InvalidDataException(
                $"SECURITY_STATUS requires at least 8 body bytes; received '{body.Length}'.");
        }

        return new SecurityStatusReport(metadata, body.ToArray());
    }
}

/// <summary>Answers CMD 0x0252 <c>SECURITY_STATUS</c> with the six zero bytes A21 expects.</summary>
/// <remarks>
/// The client sends this while a dungeon loads and the reference server answers every one of them
/// with a fixed six-byte zero body -- no envelope acceptance byte in front, which is why this does
/// not go through <c>GameCmdEnvelope</c>: the observed body starts with a zero, not a one.
///
/// Nothing is read out of the request. Its body is opaque here and upstream alike; what the client
/// needs is the answer, not an interpretation of the question.
/// </remarks>
public sealed record SecurityStatusAcknowledgement : IGameCmdMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameSecurityStatusAcknowledgement;
}

internal sealed class SecurityStatusAcknowledgementEncoder
    : GameCmdMessageEncoder<SecurityStatusAcknowledgement>
{
    private static readonly byte[] ObservedBody = new byte[6];

    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(
        SecurityStatusAcknowledgement message) =>
        OnePayload(message, ObservedBody);
}

/// <summary>Logs the report, records telemetry, and answers it.</summary>
public sealed class SecurityStatusHandler(ICommandBus commands)
    : ClientMessageHandler<SecurityStatusReport>, IProtocolCommandMessageHandler<GameSecurityStatusCommand>
{
    protected override async ValueTask HandleMessageAsync(NetworkDispatchContext context,
        SecurityStatusReport message, CancellationToken cancellationToken) =>
        _ = await commands.SendAsync(new GameSecurityStatusCommand(context, message), cancellationToken).ConfigureAwait(false);
}
