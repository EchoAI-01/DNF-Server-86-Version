using System.Net;
using System.Net.Sockets;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Data.OnlineUsers;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Networking.Runtime;

/// <summary>Optional native A21 path 2. The discovery sockets never carry peer payloads.</summary>
internal sealed class A21PartyRelayService(IPAddress bind, int port, IRelayProtocol protocol,
    ILogger<A21PartyRelayService> logger) : BackgroundService
{
    private const int Capacity = 1024;
    private readonly object gate = new();
    private readonly Dictionary<GameSessionIdentity, Peer> peers = [];
    private TcpListener? listener;

    private sealed class Peer(IRelayPeer binding, TcpClient socket)
    {
        public IRelayPeer Binding { get; } = binding;
        public GameSessionIdentity Session => Binding.Session;
        public TcpClient Socket { get; } = socket;
        public NetworkStream Stream { get; } = socket.GetStream();
        public SemaphoreSlim Writer { get; } = new(1, 1);
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (port is < 1 or > ushort.MaxValue)
        {
            logger.LogWarning("Party relay disabled because the configured TCP port is invalid");
            return Task.CompletedTask;
        }
        var tcp = new TcpListener(bind, port);
        try
        {
            tcp.Start();
        }
        catch (SocketException ex)
        {
            tcp.Stop();
            logger.LogWarning(ex, "Party relay unavailable on TCP {Port}, retaining normal login", port);
            return Task.CompletedTask;
        }
        listener = tcp;
        protocol.Listening(port);
        logger.LogInformation("A21 party relay listening on TCP {Port}", port);
        return base.StartAsync(cancellationToken);
    }

    // BackgroundService may be stopped before its worker gets a first turn.
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try { await base.StopAsync(cancellationToken).ConfigureAwait(false); }
        finally { ReleaseListener(); }
    }

    public override void Dispose()
    {
        base.Dispose();
        ReleaseListener();
    }

    private void ReleaseListener()
    {
        if (Interlocked.Exchange(ref listener, null) is not { } tcp) return;
        protocol.Listening(null);
        lock (gate) peers.Clear();
        tcp.Stop();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        if (listener is not { } tcp) return;
        var handlers = new List<Task>();
        var cleanup = RevokeAsync(lifetime.Token);
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                var socket = await tcp.AcceptTcpClientAsync(lifetime.Token).ConfigureAwait(false);
                handlers.RemoveAll(task => task.IsCompleted);
                if (handlers.Count >= Capacity)
                    socket.Dispose();
                else
                    handlers.Add(ServeAsync(socket, lifetime.Token));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (InvalidOperationException) when (stoppingToken.IsCancellationRequested) { }
        catch (SocketException ex)
        {
            logger.LogWarning(ex, "Party relay listener stopped, retaining normal login");
        }
        finally
        {
            ReleaseListener();
            await lifetime.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(handlers.Append(cleanup)).ConfigureAwait(false);
        }
    }

    private async Task RevokeAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                Peer[] snapshot;
                lock (gate) snapshot = peers.Values.ToArray();
                foreach (var stale in snapshot)
                {
                    if (stale.Binding.IsCurrent) continue;
                    stale.Socket.Dispose();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task ServeAsync(TcpClient socket, CancellationToken token)
    {
        using var client = socket;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        Peer? peer = null;
        try
        {
            client.NoDelay = true;
            var stream = client.GetStream();
            var bytes = new byte[protocol.MaximumFrameSize];
            var header = bytes.AsMemory(0, protocol.HeaderSize);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            await stream.ReadExactlyAsync(header, deadline.Token).ConfigureAwait(false);
            if (client.Client.RemoteEndPoint is not IPEndPoint remote
                || protocol.Bind(header.Span, remote.Address) is not { } binding) return;
            lock (gate)
            {
                if (listener is null || peers.ContainsKey(binding.Session) || !binding.IsCurrent) return;
                peer = new(binding, socket);
                peers.Add(peer.Session, peer);
            }
            logger.LogInformation("Party relay bound session={Session} connection={Relay}",
                peer.Session.OnlineUserId, peer.Binding.Connection);
            while (!token.IsCancellationRequested)
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(2));
                await stream.ReadExactlyAsync(header, deadline.Token).ConfigureAwait(false);
                if (binding.ReadFrameLength(header.Span) is not { } length) return;
                var frame = bytes.AsMemory(0, length);
                deadline.CancelAfter(TimeSpan.FromSeconds(5));
                await stream.ReadExactlyAsync(frame[header.Length..], deadline.Token).ConfigureAwait(false);
                await ForwardAsync(peer, frame, deadline.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            if (peer is not null)
            {
                lock (gate)
                    if (peers.GetValueOrDefault(peer.Session) == peer) peers.Remove(peer.Session);
                logger.LogInformation("Party relay closed session={Session} connection={Relay}",
                    peer.Session.OnlineUserId, peer.Binding.Connection);
            }
        }
    }

    private async Task ForwardAsync(Peer sender, Memory<byte> frame, CancellationToken token)
    {
        if (sender.Binding.Route(frame.Span) is not { } route) return;
        Peer? target;
        lock (gate)
            if (!peers.TryGetValue(route.Recipient, out target)) return;
        await target.Writer.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (!sender.Binding.PrepareWrite(target.Binding, route, frame.Span)) return;
            lock (gate)
                if (peers.GetValueOrDefault(target.Session) != target
                    || peers.GetValueOrDefault(sender.Session) != sender) return;
            await target.Stream.WriteAsync(frame, token).ConfigureAwait(false);
            sender.Binding.Forwarded(target.Binding, route);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // A partial write loses framing on this recipient only.
            target.Socket.Dispose();
        }
        finally
        {
            target.Writer.Release();
        }
    }
}
