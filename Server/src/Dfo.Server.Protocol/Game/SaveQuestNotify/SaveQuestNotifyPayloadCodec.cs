using System.Buffers.Binary;
using Dfo.Server.Abstractions.Quests;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.SaveQuestNotify;

/// <summary>
/// Reads the SAVE_QUEST_NOTIFY (CMD 0x01FB) body: <c>{u8 count, count x u32 questId}</c>.
/// </summary>
internal static class SaveQuestNotifyPayloadCodec
{
    public const int MaxSlots = IQuestNotifySelectionDomainService.MaxSlots;

    public static SaveQuestNotifyRequest Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body)
    {
        if (body.IsEmpty)
            throw new InvalidDataException("SAVE_QUEST_NOTIFY requires a one-byte count prefix.");

        var count = body[0];
        var expectedLength = 1 + (count * sizeof(int));
        if (count > MaxSlots || body.Length != expectedLength)
        {
            throw new InvalidDataException(
                $"SAVE_QUEST_NOTIFY count={count} exceeds limit {MaxSlots} or mismatches body length {body.Length}.");
        }

        if (count == 0)
            return new SaveQuestNotifyRequest(metadata, []);

        var questIds = new int[count];
        for (var index = 0; index < count; index++)
        {
            var questId = BinaryPrimitives.ReadInt32LittleEndian(body[(1 + (index * sizeof(int)))..]);
            if (questId <= 0 || Array.IndexOf(questIds, questId, 0, index) >= 0)
            {
                throw new InvalidDataException(
                    $"SAVE_QUEST_NOTIFY contains invalid or duplicate quest id '{questId}' at slot {index}.");
            }

            questIds[index] = questId;
        }

        return new SaveQuestNotifyRequest(metadata, questIds);
    }
}
