using Dfo.Server.Application.Commands;
using Dfo.Server.Application.Dispatching;
using Dfo.Server.Data.Networking;
using Microsoft.Extensions.DependencyInjection;

namespace Dfo.Server.Protocol.Game.SaveQuestNotify;

/// <summary>What the SaveQuestNotify slice registers; called once from <see cref="Dfo.Server.Protocol.ProtocolModule"/>.</summary>
internal static class SaveQuestNotifyRegistration
{
    internal static IServiceCollection AddSaveQuestNotifySlice(this IServiceCollection services)
    {
        services.AddProtocolCommandHandler<GameSaveQuestNotifyCommand, bool, GameSaveQuestNotifyCommandHandler>(
            new ProtocolCommandMessageBinding(ClientMessageType.GameSaveQuestNotify, typeof(SaveQuestNotifyRequest)));
        services.RegisterProtocolMessageHandler<SaveQuestNotifyHandler, SaveQuestNotifyRequest, GameSaveQuestNotifyCommand>(
            ClientMessageType.GameSaveQuestNotify);
        services.AddGameCmdMessageDecoder<SaveQuestNotifyDecoder>(ClientMessageType.GameSaveQuestNotify);
        return services;
    }
}
