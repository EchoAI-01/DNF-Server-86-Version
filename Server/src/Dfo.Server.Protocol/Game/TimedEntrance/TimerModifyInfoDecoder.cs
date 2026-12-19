using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.TimedEntrance;

internal sealed class TimerModifyInfoDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage? Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body) =>
        new TimerModifyInfoRequest(metadata, TimerModifyInfoPayloadCodec.Decode(body));
}
