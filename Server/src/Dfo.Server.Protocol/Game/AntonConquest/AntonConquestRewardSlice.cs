using System.Buffers.Binary;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.AntonConquest;

internal sealed record AntonAwakeningModeRewardLine(
    ushort UserId,
    byte CardType,
    uint Flags,
    uint ItemId,
    uint Quantity);

internal sealed record AntonAwakeningModeRewardMessage(
    IReadOnlyList<AntonAwakeningModeRewardLine> Entries) : IGameNotiMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameAntonAwakeningModeReward;
}

internal sealed class AntonAwakeningModeRewardEncoder
    : GameNotiMessageEncoder<AntonAwakeningModeRewardMessage>
{
    private const int EntrySize = sizeof(ushort) + sizeof(byte) + sizeof(uint) * 3;

    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(AntonAwakeningModeRewardMessage message)
    {
        var body = new byte[sizeof(uint) + message.Entries.Count * EntrySize];
        BinaryPrimitives.WriteUInt32LittleEndian(body, checked((uint)message.Entries.Count));
        var offset = sizeof(uint);
        foreach (var entry in message.Entries)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset, sizeof(ushort)), entry.UserId);
            body[offset + 2] = entry.CardType;
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 3, sizeof(uint)), entry.Flags);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 7, sizeof(uint)), entry.ItemId);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(offset + 11, sizeof(uint)), entry.Quantity);
            offset += EntrySize;
        }
        return OnePayload(message, body);
    }
}

internal sealed record ExerciseModeClearMessage(uint Value = 0) : IGameNotiMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameExerciseModeClear;
}

internal sealed class ExerciseModeClearEncoder
    : GameNotiMessageEncoder<ExerciseModeClearMessage>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(ExerciseModeClearMessage message)
    {
        var body = new byte[sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(body, message.Value);
        return OnePayload(message, body);
    }
}

internal static class AntonConquestRegistration
{
    internal static void AddAntonConquestSlice(this IServiceCollection services)
    {
        services.AddGameNotiMessageEncoder<AntonAwakeningModeRewardMessage, AntonAwakeningModeRewardEncoder>();
        services.AddGameNotiMessageEncoder<ExerciseModeClearMessage, ExerciseModeClearEncoder>();
    }
}
