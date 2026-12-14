using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game;

/// <summary>S2C NOTI 0x00B4 (ONE_DAY_LETHE_INIT) popup selector confirmed from A21 RVA 0x00D67A10.</summary>
public enum OneDayLetheInitKind : byte
{
    /// <summary>Displays DSTR 0x11606: contract expired and skill tree restored/finalized.</summary>
    Expired = 1,

    /// <summary>Displays DSTR 0x0B41B formatted with the 1-based skill page number.</summary>
    SnapshotSaved = 2,
}

/// <summary>S2C NOTI 0x00B4 (ONE_DAY_LETHE_INIT): Lethe contract snapshot/expiry popup.</summary>
/// <remarks>
/// Confirmed from A21 RVA 0x00D67A10: body is 2 bytes (<c>u8 kind</c>, <c>u8 param</c>).
/// Kind 1 displays DSTR 0x11606 (expired); kind 2 formats DSTR 0x0B41B with the 1-based skill page number.
/// </remarks>
public sealed record OneDayLetheInitNotification(OneDayLetheInitKind Kind, byte Param) : IGameNotiMessage
{
    public ServerMessageType MessageType => ServerMessageType.GameOneDayLetheInit;

    public static OneDayLetheInitNotification FromDomain(LetheContractNotice notice) =>
        notice.Kind switch
        {
            LetheContractNoticeKind.Expired => new(OneDayLetheInitKind.Expired, 0),
            LetheContractNoticeKind.SnapshotCaptured => new(
                OneDayLetheInitKind.SnapshotSaved,
                checked((byte)((notice.PageIndex ?? 0) + 1))),
            _ => throw new ArgumentOutOfRangeException(nameof(notice), notice.Kind, "Unsupported Lethe contract notice kind."),
        };
}

internal sealed class OneDayLetheInitEncoder : GameNotiMessageEncoder<OneDayLetheInitNotification>
{
    protected override IReadOnlyList<GameMessagePayload> EncodePayloads(OneDayLetheInitNotification message) =>
        OnePayload(message, new byte[] { (byte)message.Kind, message.Param });
}
