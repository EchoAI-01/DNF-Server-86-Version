using System.Net;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.Parties;

namespace Dfo.Server.Abstractions.Networking;

/// <summary>The transport reads a fixed header before each handshake or data frame.</summary>
public interface IRelayProtocol
{
    int HeaderSize { get; }
    int MaximumFrameSize { get; }
    void Listening(int? port);
    IRelayPeer? Bind(ReadOnlySpan<byte> header, IPAddress remote);
}

/// <summary>One sequential reader per binding. A different peer may concurrently target this connection.</summary>
public interface IRelayPeer
{
    GameSessionIdentity Session { get; }
    Guid Connection { get; }
    bool IsCurrent { get; }
    int? ReadFrameLength(ReadOnlySpan<byte> header);
    RelayRoute? Route(ReadOnlySpan<byte> frame);
    bool PrepareWrite(IRelayPeer target, RelayRoute route, Span<byte> frame);
    void Forwarded(IRelayPeer target, RelayRoute route);
}

/// <summary>The recipient selects the writer. The protocol must revalidate the snapshot after waiting.</summary>
public readonly record struct RelayRoute(GameSessionIdentity Recipient, CharacterId Source, PartyKey Party);
