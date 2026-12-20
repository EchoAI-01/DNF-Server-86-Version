using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Protocol.Game.SaveQuestNotify;

public sealed record SaveQuestNotifyRequest(
    GameMessageMetadata Metadata,
    IReadOnlyList<int> QuestIds) : IClientNetworkMessage
{
    public ClientMessageType MessageType => ClientMessageType.GameSaveQuestNotify;
}
