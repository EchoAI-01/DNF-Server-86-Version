using System.Net;
using System.Net.Sockets;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Networking.Runtime;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dfo.Server.Networking.Tests.Runtime;

[Trait("Category", "Unit")]
public sealed class A21PartyRelayServiceTests
{
    [Fact]
    public async Task Incomplete_hello_expires_and_stop_releases_the_listener_and_pending_reads()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        var protocol = new TestProtocol();
        var port = TestTcpPorts.Allocate();
        using var service = Create(port, protocol);
        await service.StartAsync(ct);
        Assert.Equal(port, protocol.Port);
        using var stalled = new TcpClient();
        await stalled.ConnectAsync(IPAddress.Loopback, port, ct);
        await stalled.GetStream().WriteAsync(new byte[] { 0, 0, 12 }, ct);
        Assert.Equal(0, await stalled.GetStream().ReadAsync(new byte[1], ct));
        using var pending = new TcpClient();
        await pending.ConnectAsync(IPAddress.Loopback, port, ct);
        await service.StopAsync(ct);
        Assert.Null(protocol.Port);
        using var replacement = Create(port, protocol);
        await replacement.StartAsync(ct);
        Assert.Equal(port, protocol.Port);
        await replacement.StopAsync(ct);
        Assert.Null(protocol.Port);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(65536)]
    public async Task Invalid_listener_never_offers_a_login_identity(int port)
    {
        var protocol = new TestProtocol();
        using var service = Create(port, protocol);
        await service.StartAsync(CancellationToken.None);
        Assert.Null(protocol.Port);
        await service.StopAsync(CancellationToken.None);
    }

    private static A21PartyRelayService Create(int port, TestProtocol protocol) =>
        new(IPAddress.Loopback, port, protocol, NullLogger<A21PartyRelayService>.Instance);

    private sealed class TestProtocol : IRelayProtocol
    {
        public int? Port { get; private set; }
        public void Listening(int? port) => Port = port;
        public int HeaderSize => 8;
        public int MaximumFrameSize => 1024;
        public IRelayPeer? Bind(ReadOnlySpan<byte> header, IPAddress remote) => null;
    }
}
