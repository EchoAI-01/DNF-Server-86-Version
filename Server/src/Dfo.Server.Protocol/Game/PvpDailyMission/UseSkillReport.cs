using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.PvpDailyMission;

/// <summary>
/// CMD 0x0026 <c>USE_SKILL</c>: the client reporting a skill cast it has already drawn.
/// Consumed by PvP daily mission tracking and awakening challenge progress.
/// </summary>
public sealed record UseSkillReport(GameMessageMetadata Metadata, byte[] Body) : IClientNetworkMessage
{
    public ClientMessageType MessageType => ClientMessageType.GameUseSkill;
}

internal sealed class UseSkillDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body) =>
        new UseSkillReport(metadata, body.ToArray());
}
