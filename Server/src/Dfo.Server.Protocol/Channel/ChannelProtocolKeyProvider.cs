using Dfo.Server.Abstractions.Timing;
using Microsoft.Extensions.DependencyInjection;
namespace Dfo.Server.Protocol.Channel;

/// <summary>
/// Derives the legacy key shared by Channel connection and encrypted response protocols.
/// </summary>
public sealed class ChannelProtocolKeyProvider([FromKeyedServices(InfrastructureTime.Key)] TimeProvider timeProvider)
{
    public string GetCurrentKey() => ChannelProtocolKey.ForLocalTime(timeProvider.GetLocalNow());
}
