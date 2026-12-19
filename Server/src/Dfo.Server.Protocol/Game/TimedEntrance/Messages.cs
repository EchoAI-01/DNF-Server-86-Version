using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.TimedEntrance;

/// <summary>
/// C2S CMD 0x026B <c>TIMER_MODIFY_INFO</c>: sent by the party leader's client when 39717
/// (<c>gentInfiltrateStartRoom.obj</c>) starts the local countdown (A21 RVA 0x00BDA353, 4B u32 seconds).
/// </summary>
public sealed record TimerModifyInfoRequest(GameMessageMetadata Metadata, uint ConfiguredSeconds)
    : IClientNetworkMessage
{
    public ClientMessageType MessageType => ClientMessageType.GameTimerModifyInfo;
}
