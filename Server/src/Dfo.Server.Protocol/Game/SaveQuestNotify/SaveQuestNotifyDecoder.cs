using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.SaveQuestNotify;

internal sealed class SaveQuestNotifyDecoder : IGameMessageDecoder
{
    public IClientNetworkMessage Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body) =>
        SaveQuestNotifyPayloadCodec.Decode(metadata, body);
}
