using System.Net;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.OnlineUsers;
using Dfo.Server.Data.Parties;
using Dfo.Server.Protocol.Game.Party;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Protocol.Tests.Game.Party;

[Trait("Category", "Unit")]
public sealed class A21PartyRelayProtocolTests
{
    private readonly Access access = new();
    private A21PartyRelayProtocol Protocol => new(access, NullLogger<A21PartyRelayProtocol>.Instance);

    [Fact]
    public void Handshake_and_data_have_distinct_layouts_and_the_sender_must_match()
    {
        var protocol = Protocol;
        Assert.Null(protocol.Bind(Hex("00000C00 01000200 02000200"), IPAddress.Loopback));
        Assert.Null(protocol.Bind(Hex("01000C00 01000200 01000200"), IPAddress.Loopback));
        Assert.Null(protocol.Bind(Hex("00000D00 01000200 01000200"), IPAddress.Loopback));
        var peer = Assert.IsAssignableFrom<IRelayPeer>(
            protocol.Bind(Hex("00000C00 01000200 01000200"), IPAddress.Loopback));
        Assert.Null(peer.ReadFrameLength(Hex("00000C00 01000200 01000200")));
        Assert.Null(peer.ReadFrameLength(Hex("01000D00 02000200 16000000")));
        Assert.Null(peer.ReadFrameLength(Hex("01000C00 01000200 16000000")));
        Assert.Null(peer.ReadFrameLength(Hex("01000120 01000200 16000000")));
        Assert.Equal(8192, peer.ReadFrameLength(Hex("01000020 01000200 16000000")));
    }

    [Fact]
    public void Rechecks_the_party_before_writing_and_only_translates_the_two_identities()
    {
        var protocol = Protocol;
        var sender = protocol.Bind(Hex("00000C00 01000200 01000200"), IPAddress.Loopback)!;
        var receiver = protocol.Bind(Hex("00000C00 02000200 02000200"), IPAddress.Loopback)!;
        var frame = Hex("01000F00 01000200 16000000 AABBCC");
        Assert.Equal(frame.Length, sender.ReadFrameLength(frame.AsSpan(0, protocol.HeaderSize)));
        var route = Assert.IsType<RelayRoute>(sender.Route(frame));
        Assert.Equal(receiver.Session, route.Recipient);
        access.Party = PartyKey.Real(2);
        Assert.False(sender.PrepareWrite(receiver, route, frame));
        Assert.Equal(Hex("01000F00 01000200 16000000 AABBCC"), frame);

        var current = Assert.IsType<RelayRoute>(sender.Route(frame));
        Assert.False(sender.PrepareWrite(sender, current, frame));
        Assert.True(sender.PrepareWrite(receiver, current, frame));
        Assert.Equal(Hex("01000F00 0B000000 02000200 AABBCC"), frame);
    }

    private static byte[] Hex(string bytes) => Convert.FromHexString(bytes.Replace(" ", ""));

    private sealed class Access : IPartyRelayAccess
    {
        private readonly GameSessionIdentity left = new(OnlineUserId.New(), new("left"));
        private readonly GameSessionIdentity right = new(OnlineUserId.New(), new("right"));
        public PartyKey Party { get; set; } = PartyKey.Real(1);
        public void Listening(int? port) { }
        public bool IsCurrent(GameSessionIdentity session) => session == left || session == right;
        public GameSessionIdentity? Resolve(int identity, IPAddress address) =>
            identity switch { 0x20001 => left, 0x20002 => right, _ => null };

        public bool TryRoute(GameSessionIdentity sender, CharacterId destination, out CharacterId source,
            out GameSessionIdentity recipient, out PartyKey party)
        {
            source = new(11);
            recipient = right;
            party = Party;
            return sender == left && destination == new CharacterId(22);
        }
    }
}
