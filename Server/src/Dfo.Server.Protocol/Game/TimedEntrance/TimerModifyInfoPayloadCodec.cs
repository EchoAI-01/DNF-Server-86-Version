using System.Buffers.Binary;

namespace Dfo.Server.Protocol.Game.TimedEntrance;

internal static class TimerModifyInfoPayloadCodec
{
    public const int BodyLength = 4;

    public static uint Decode(ReadOnlySpan<byte> body)
    {
        if (body.Length < BodyLength)
            throw new InvalidDataException($"TIMER_MODIFY_INFO requires {BodyLength} body bytes; received '{body.Length}'.");
        return BinaryPrimitives.ReadUInt32LittleEndian(body);
    }
}
