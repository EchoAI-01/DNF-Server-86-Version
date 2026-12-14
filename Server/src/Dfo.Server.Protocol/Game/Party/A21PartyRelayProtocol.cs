using System.Buffers.Binary;
using System.Net;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.Parties;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Protocol.Game.Party;

internal sealed class A21PartyRelayProtocol(IPartyRelayAccess access, ILogger<A21PartyRelayProtocol> logger)
    : IRelayProtocol
{
    private const int HeaderLength = 12;
    private const int MaxFrame = 8192;
    public int HeaderSize => HeaderLength;
    public int MaximumFrameSize => MaxFrame;

    public void Listening(int? port) => access.Listening(port);

    public IRelayPeer? Bind(ReadOnlySpan<byte> header, IPAddress remote)
    {
        if (header.Length != HeaderSize || BinaryPrimitives.ReadUInt16LittleEndian(header) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(header[2..]) != HeaderSize) return null;
        var identity = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        if (BinaryPrimitives.ReadInt32LittleEndian(header[8..]) != identity
            || access.Resolve(identity, remote) is not { } session) return null;
        return new Peer(access, logger, session, identity);
    }

    private sealed class Peer(IPartyRelayAccess access, ILogger logger, GameSessionIdentity session, int identity)
        : IRelayPeer
    {
        private readonly int loginIdentity = identity;
        private readonly HashSet<Guid> destinations = [];
        private PartyKey lastParty;

        public GameSessionIdentity Session { get; } = session;
        public Guid Connection { get; } = Guid.NewGuid();
        public bool IsCurrent => access.IsCurrent(Session);

        public int? ReadFrameLength(ReadOnlySpan<byte> header)
        {
            if (header.Length != HeaderLength || BinaryPrimitives.ReadUInt16LittleEndian(header) != 1
                || BinaryPrimitives.ReadInt32LittleEndian(header[4..]) != loginIdentity) return null;
            var length = BinaryPrimitives.ReadUInt16LittleEndian(header[2..]);
            return length > HeaderLength && length <= MaxFrame ? length : null;
        }

        public RelayRoute? Route(ReadOnlySpan<byte> frame)
        {
            var destination = new CharacterId(BinaryPrimitives.ReadInt32LittleEndian(frame[8..]));
            return access.TryRoute(Session, destination, out var source, out var recipient, out var party)
                ? new RelayRoute(recipient, source, party) : null;
        }

        public bool PrepareWrite(IRelayPeer target, RelayRoute route, Span<byte> frame)
        {
            // Membership or character selection can change while another sender owns the writer.
            if (target is not Peer recipient || recipient.Session != route.Recipient || Route(frame) != route)
                return false;

            // NOTI 000B names characters. A21 compares the incoming destination to LOGIN+5.
            BinaryPrimitives.WriteInt32LittleEndian(frame[4..], route.Source.Value);
            BinaryPrimitives.WriteInt32LittleEndian(frame[8..], recipient.loginIdentity);
            return true;
        }

        public void Forwarded(IRelayPeer target, RelayRoute route)
        {
            if (lastParty != route.Party || destinations.Count >= 16)
            {
                destinations.Clear();
                lastParty = route.Party;
            }
            if (destinations.Add(target.Connection))
                logger.LogInformation("Party relay forwarded party={Party} from={From} to={To}",
                    route.Party.Value, Connection, target.Connection);
        }
    }
}
