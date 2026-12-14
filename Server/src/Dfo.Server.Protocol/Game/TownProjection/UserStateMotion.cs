using System.Buffers.Binary;
using Dfo.Server.Abstractions.Characters;
using Dfo.Server.Abstractions.DomainEvents;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Sessions;
using Dfo.Server.Abstractions.World;
using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.Party;

namespace Dfo.Server.Protocol.Game.TownProjection;

public sealed record UserStateMotionRequest(GameMessageMetadata Metadata, short X, short Y, byte Direction,
    ushort Motion, byte Action, ushort ActionParameter, byte Reserved, ushort ReservedWord) : IClientNetworkMessage
{
    public ClientMessageType MessageType => ClientMessageType.GameUserStateMotion;
}

internal sealed class UserStateMotionDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body)
    {
        if (body.Length != 13)
            throw new InvalidDataException($"USER_STATE_MOTION requires 13 bytes, received {body.Length}.");
        return new UserStateMotionRequest(metadata, BinaryPrimitives.ReadInt16LittleEndian(body),
            BinaryPrimitives.ReadInt16LittleEndian(body[2..]), body[4], BinaryPrimitives.ReadUInt16LittleEndian(body[5..]),
            body[7], BinaryPrimitives.ReadUInt16LittleEndian(body[8..]), body[10], BinaryPrimitives.ReadUInt16LittleEndian(body[11..]));
    }
}

internal sealed record UserStateMotionNotification(ushort WireUserId, short X, short Y, byte Direction,
    ushort Motion, byte Action) : IGameNotiMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameUserStateMotion;
}

internal sealed class UserStateMotionEncoder : GameNotiMessageEncoder<UserStateMotionNotification>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(UserStateMotionNotification message)
    {
        var body = new byte[15];
        BinaryPrimitives.WriteUInt16LittleEndian(body, message.WireUserId);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(2), message.X);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(4), message.Y);
        body[6] = message.Direction;
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(7), message.Motion);
        body[9] = message.Action;
        // Stop and move have no action parameter. The three reserved bytes also stay zero.
        return OnePayload(message, body);
    }
}

public sealed record GameUserStateMotionCommand(NetworkDispatchContext Dispatch, UserStateMotionRequest Input) : IProtocolCommand<bool>
{
    public IClientNetworkMessage Message => Input;
    public ProtocolFrameMetadata Frame => new ProtocolFrameMetadata.Game(Input.Metadata);
}

public sealed class UserStateMotionHandler(ICommandBus commands) : ClientMessageHandler<UserStateMotionRequest>,
    IProtocolCommandMessageHandler<GameUserStateMotionCommand>
{
    protected override async ValueTask HandleMessageAsync(NetworkDispatchContext context, UserStateMotionRequest message,
        CancellationToken token) =>
        _ = await commands.SendAsync(new GameUserStateMotionCommand(context, message), token).ConfigureAwait(false);
}

internal sealed class GameUserStateMotionCommandHandler(ISelectedSessionDomainService sessions,
    IOnlineCharacterRuntimeDomainService characters, ITownDisguiseDomainService disguises, ITownAreaDomainService areas,
    ICommandProjections projections, TimeProvider clock) : ICommandHandler<GameUserStateMotionCommand, bool>
{
    public async ValueTask<bool> HandleAsync(CommandExecutionContext context, GameUserStateMotionCommand command,
        CancellationToken token)
    {
        var input = command.Input;
        // Only the town stop/move pair is established. Action 5 has separate game-mode semantics.
        if (input.Action is not (0 or 2) || input.Direction is < 1 or > 9
            || input.ActionParameter != 0 || input.Reserved != 0 || input.ReservedWord != 0)
            return false;
        var session = sessions.FindByConnection(command.Dispatch.Connection.ConnectionId);
        if (session is null || !sessions.IsInWorld(session) || characters.StandingOf(session) is not { } before
            || disguises.ActiveDisguiseOf(session, clock.GetUtcNow()) is not { Kind: TownDisguiseModelKind.Monster })
            return false;

        // StepTo returns null for unchanged coordinates. The animation can still change in place.
        characters.StepTo(session, input.X, input.Y, input.Direction);
        var current = areas.Find(before.Area);
        var own = current?.Members.SingleOrDefault(member => member.Session == session);
        if (own is null) return false;
        await TownMovementProjection.ProjectStepToObserversAsync(sessions, projections, current!, own,
            input.Motion, input.Action, token).ConfigureAwait(false);
        return true;
    }
}
