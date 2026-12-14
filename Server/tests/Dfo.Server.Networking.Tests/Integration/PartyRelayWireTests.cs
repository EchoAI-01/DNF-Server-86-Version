using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Dfo.Server.Networking.Tests.Characterization;
using Dfo.Server.Testing;
using static Dfo.Server.Networking.Tests.Characterization.CharacterizationSteps;

namespace Dfo.Server.Networking.Tests.Integration;

[Collection(CharacterizationCollection.Name)]
public sealed class PartyRelayWireTests
{
    [PvfFact]
    public async Task Disabled_relay_keeps_login_and_republishes_only_changed_peer_values_to_both_members()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(null, ct);
        var (a, b) = await TwoPlayersInTownAsync(server, ct);
        using var first = a;
        using var second = b;
        Assert.Equal(10128, Identity(a));
        await FormPartyAsync(a, b, ct);
        var before = new[] { a, b }.ToDictionary(c => c, c => c.Frames.Count());
        foreach (ushort port in new ushort[] { 30976, 30976, 30977, 0 })
            await a.SendAsync(0x0002, [5, 172, 17, 208, 1, 172, 17, 208, 1, (byte)(port >> 8),
                (byte)(port & 255), 0, 2, 0, 0], ct);
        await FenceAllAsync(ct, a, b);
        foreach (var client in before.Keys)
        {
            var updates = client.Frames.Skip(before[client]).Where(frame => frame.Is(0, 0x000B));
            Assert.Equal<ushort>([30976, 30977, 10000], updates.Select(frame =>
                BinaryPrimitives.ReadUInt16BigEndian(frame.Body[(Offset(frame, a.WireUserId) + 10)..])));
            Assert.False(client.IsClosed);
        }
    }

    [PvfFact]
    public async Task Login_grants_forward_only_between_current_party_members()
    {
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        var port = TestTcpPorts.Allocate();
        await using var server = await CharacterizationHost.StartAsync(Options(port), ct);
        var (a, b) = await TwoPlayersInTownAsync(server, ct);
        using var first = a;
        using var second = b;
        var left = Identity(a);
        var right = Identity(b);
        Assert.NotEqual(left, right);
        Assert.True(left > ushort.MaxValue && right > ushort.MaxValue);
        await FormPartyAsync(a, b, ct);
        var roster = a.Frames.Last(frame => frame.Is(0, 0x000B));
        var aId = Character(roster, a.WireUserId);
        var bId = Character(roster, b.WireUserId);
        using var unknown = await ConnectAsync(port, Frame(0, 10128, 10128), ct);
        await ClosedAsync(unknown, ct);
        using var invalid = await ConnectAsync(port, Frame(0, left, right), ct);
        await ClosedAsync(invalid, ct);
        using var from = await ConnectAsync(port, Frame(0, left, left), ct);
        using var to = await ConnectAsync(port, Frame(0, right, right), ct);
        var data = Frame(1, left, bId, 42);
        var reply = Frame(1, right, aId, 99);
        // Both clients may probe before the other is bound. Retry on that initial race.
        var received = new byte[data.Length];
        var read = to.GetStream().ReadExactlyAsync(received, ct).AsTask();
        while (!read.IsCompleted)
        {
            await from.GetStream().WriteAsync(data, ct);
            await Task.WhenAny(read, Task.Delay(100, ct));
            ct.ThrowIfCancellationRequested();
        }
        await read;
        Assert.Equal(Frame(1, aId, right, 42), received);
        await to.GetStream().WriteAsync(reply, ct);
        await from.GetStream().ReadExactlyAsync(received, ct);
        Assert.Equal(Frame(1, bId, left, 99), received);
        using var outsider = await server.EnterWorldAsync("outsider", "other-player", "Outside", ct);
        var other = Identity(outsider);
        using var crossParty = await ConnectAsync(port, Frame(0, other, other), ct);
        var oversized = Frame(1, other, aId);
        BinaryPrimitives.WriteUInt16LittleEndian(oversized.AsSpan(2), 8193);
        byte[] attempts = [.. Frame(1, other, aId, 77), .. oversized];
        await crossParty.GetStream().WriteAsync(attempts, ct);
        await ClosedAsync(crossParty, ct);
        // The legitimate frame must be next. The outsider was authenticated on the same IP.
        await to.GetStream().WriteAsync(reply, ct);
        await from.GetStream().ReadExactlyAsync(received, ct);
        Assert.Equal(Frame(1, bId, left, 99), received);
        using var duplicate = await ConnectAsync(port, Frame(0, left, left), ct);
        await ClosedAsync(duplicate, ct);
        await b.SendAsync(0x000D, [], ct);
        await FenceAllAsync(ct, a, b);
        await to.GetStream().WriteAsync(reply, ct);
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(ct);
        silence.CancelAfter(TimeSpan.FromMilliseconds(400));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await from.GetStream().ReadExactlyAsync(received, silence.Token));
        await from.GetStream().WriteAsync(Frame(1, right, bId, 42), ct);
        await ClosedAsync(from, ct);
        b.Dispose();
        await ClosedAsync(to, ct);
        using var stale = await ConnectAsync(port, Frame(0, right, right), ct);
        await ClosedAsync(stale, ct);
    }

    [PvfFact]
    public async Task An_occupied_relay_port_keeps_normal_game_login_available()
    {
        using var occupied = new TcpListener(IPAddress.Any, 0);
        occupied.Start();
        using var timeout = new CancellationTokenSource(CharacterizationCollection.Budget);
        var ct = timeout.Token;
        await using var server = await CharacterizationHost.StartAsync(
            Options(((IPEndPoint)occupied.LocalEndpoint).Port), ct);
        using var player = await server.EnterWorldAsync("fallback", "fallback-player", "Fallback", ct);
        Assert.Equal(10128, Identity(player));
    }

    private static CharacterizationOptions Options(int port) => new()
    {
        Settings = new Dictionary<string, string?>
        {
            ["Networking:PartyRelayEnabled"] = "true",
            ["GameLogin:EndpointPortA"] = port.ToString(),
        },
    };

    private static int Identity(WireClient client) =>
        BinaryPrimitives.ReadInt32LittleEndian(client.Frames.Single(f => f.Is(1, 1)).Body[5..]);

    private static int Character(WireFrame roster, ushort user) =>
        BinaryPrimitives.ReadInt32LittleEndian(roster.Body[(Offset(roster, user) + 12)..]);

    private static int Offset(WireFrame roster, ushort user)
    {
        for (var i = 1; i < roster.Body.Length; i += 22)
            if (BinaryPrimitives.ReadUInt16LittleEndian(roster.Body[i..]) == user)
                return i;
        throw new InvalidOperationException("Member missing from NOTI 0x000B.");
    }

    private static byte[] Frame(ushort type, int from, int to, params byte[] payload)
    {
        var bytes = new byte[12 + payload.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(bytes, type);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), (ushort)bytes.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), from);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), to);
        payload.CopyTo(bytes, 12);
        return bytes;
    }

    private static async Task<TcpClient> ConnectAsync(int port, byte[] hello, CancellationToken ct)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, ct);
        await client.GetStream().WriteAsync(hello.AsMemory(0, 3), ct);
        await client.GetStream().WriteAsync(hello.AsMemory(3), ct);
        return client;
    }

    private static async Task ClosedAsync(TcpClient client, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            Assert.Equal(0, await client.GetStream().ReadAsync(new byte[1], deadline.Token));
        }
        catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
        {
            // A forged header is rejected before reading its payload. TCP may reset with unread bytes.
        }
    }
}
