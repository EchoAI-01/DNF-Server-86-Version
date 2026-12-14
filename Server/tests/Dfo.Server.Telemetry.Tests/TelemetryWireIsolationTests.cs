using System.Buffers.Binary;
using System.Net;
using System.Reflection;
using Dfo.Server.Abstractions.Networking;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;
using Dfo.Server.Networking.Framing;
using Dfo.Server.Networking.Runtime;
using Dfo.Server.Protocol.Game;
using Dfo.Server.Protocol.Game.MapEntryReports;
using Dfo.Server.Telemetry.Ingress;
using Dfo.Server.Telemetry.Parsers;
using Dfo.Server.Telemetry.Processing;
using Dfo.Server.Telemetry.Storage;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TouchSocket.Core;
using TouchSocket.Sockets;

namespace Dfo.Server.Telemetry.Tests;

[Trait("Category", "Unit")]
public sealed class TelemetryWireIsolationTests : IDisposable
{
    private readonly string tempDir = Path.Combine(
        Path.GetTempPath(),
        "dfo-telemetry-wire-" + Guid.NewGuid().ToString("N"));

    private readonly List<string> createdDatabases = [];

    public TelemetryWireIsolationTests()
    {
        Directory.CreateDirectory(tempDir);
    }

    public void Dispose()
    {
        foreach (var dbPath in createdDatabases)
        {
            using var conn = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(dbPath),
                Mode = SqliteOpenMode.ReadWriteCreate,
                Pooling = true,
            }.ToString());
            SqliteConnection.ClearPool(conn);
        }

        try
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore transient Windows file lock on cleanup.
        }
    }

    private string RegisterDb(string fileName)
    {
        var path = Path.Combine(tempDir, fileName);
        createdDatabases.Add(path);
        return path;
    }

    [Fact]
    public async Task MalformedTelemetryFrame_BypassesGameplayAndDoesNotDropSession_WhileGameplayFramesStillDispatchWithPreservedOrdinal()
    {
        var dbPath = RegisterDb("wire.db");
        var options = new TelemetryOptions
        {
            DatabasePath = dbPath,
            BatchSize = 8,
            FlushIntervalMs = 50,
            ShutdownDrainTimeoutMs = 3000,
        };
        TelemetryRouteRegistration[] routes =
        [
            TelemetryRouteRegistration.ForGameMessage(ClientMessageType.GameClientSpecProfile, TelemetryCategory.Hardware),
        ];
        var pipeline = new GameTelemetryPipeline(
            options,
            routes,
            new DefaultTelemetrySessionContextResolver(TimeProvider.System),
            TimeProvider.System,
            NullLogger<GameTelemetryPipeline>.Instance);
        var database = new TelemetrySqliteDatabase(options, TimeProvider.System, NullLogger<TelemetrySqliteDatabase>.Instance);
        var store = new TelemetrySqliteStore(database);
        var query = new TelemetryQueryService(store, pipeline);
        var worker = new TelemetryBackgroundService(
            pipeline,
            [new ClientSpecProfileParser()],
            store,
            options,
            TimeProvider.System,
            NullLogger<TelemetryBackgroundService>.Instance);

        await worker.StartAsync(CancellationToken.None);

        var connections = new TouchSocketConnectionRegistry();
        var session = DispatchProxy.Create<ISession, Session>();
        connections.Add(session, NetworkEndpointKind.Game);
        var dispatcher = new RecordingDispatcher();
        var services = new ServiceCollection().AddSingleton<GameplayProbeDecoder>().BuildServiceProvider();
        var decoders = new GameMessageDecoderRegistry(
            [new GameMessageDecoderRegistration(0x01, 0x0003, typeof(GameplayProbeDecoder))],
            routes,
            services);
        var plugin = new GameNetworkPlugin(
            connections,
            null!,
            dispatcher,
            decoders,
            pipeline,
            NullLogger<GameNetworkPlugin>.Instance);

        // 1. Send a deliberately malformed 0x00C2 CLIENT_SPEC_PROFILE (only 4 bytes instead of 362).
        // Previously this threw InvalidDataException on the receive path and dropped the TCP session.
        var malformedTelemetry = BuildFrame(selector: 0x01, type: 0x00C2, sequence: 10, body: [0xDE, 0xAD, 0xBE, 0xEF]);
        await plugin.OnTcpReceived(session, new ReceivedDataEventArgs(ReadOnlyMemory<byte>.Empty, malformedTelemetry));
        Assert.Empty(dispatcher.Messages);

        // 2. Send a normal gameplay frame on the same connection: must dispatch cleanly and observe ordinal=2.
        var gameplayFrame = BuildFrame(selector: 0x01, type: 0x0003, sequence: 11, body: []);
        await plugin.OnTcpReceived(session, new ReceivedDataEventArgs(ReadOnlyMemory<byte>.Empty, gameplayFrame));
        var dispatched = Assert.Single(dispatcher.Messages);
        var probe = Assert.IsType<GameplayProbeMessage>(dispatched);
        Assert.Equal(2L, probe.Metadata.InboundOrdinal);

        // 3. Send an unregistered unknown frame: neither telemetry nor gameplay decoder claims it, no throw.
        var unknownFrame = BuildFrame(selector: 0x01, type: 0x7FFF, sequence: 12, body: [0x01]);
        await plugin.OnTcpReceived(session, new ReceivedDataEventArgs(ReadOnlyMemory<byte>.Empty, unknownFrame));
        Assert.Single(dispatcher.Messages);

        await worker.StopAsync(CancellationToken.None);

        var health = query.GetHealth();
        var stored = await query.QueryEventsAsync(new TelemetryEventQuery { MessageTypeCode = 0x00C2 });
        Assert.True(
            stored.Count == 1,
            $"Expected 1 persisted 0x00C2 event, got {stored.Count}. Health={health}");
        var failedEvent = stored[0];
        Assert.Equal(TelemetryParseStatus.ParseFailed, failedEvent.ParseStatus);
        Assert.Equal("DEADBEEF", failedEvent.RawHex);
        Assert.Equal((ushort)10, failedEvent.Sequence);
    }

    [Fact]
    public async Task SecurityStatusHandler_StillSendsAckAndRecordsTelemetryIntoIsolatedDatabase()
    {
        var dbPath = RegisterDb("security.db");
        var options = new TelemetryOptions
        {
            DatabasePath = dbPath,
            BatchSize = 8,
            FlushIntervalMs = 50,
            ShutdownDrainTimeoutMs = 3000,
        };
        var pipeline = new GameTelemetryPipeline(
            options,
            [],
            new DefaultTelemetrySessionContextResolver(TimeProvider.System),
            TimeProvider.System,
            NullLogger<GameTelemetryPipeline>.Instance);
        var database = new TelemetrySqliteDatabase(options, TimeProvider.System, NullLogger<TelemetrySqliteDatabase>.Instance);
        var store = new TelemetrySqliteStore(database);
        var query = new TelemetryQueryService(store, pipeline);
        var worker = new TelemetryBackgroundService(
            pipeline,
            [new SecurityStatusParser()],
            store,
            options,
            TimeProvider.System,
            NullLogger<TelemetryBackgroundService>.Instance);

        await worker.StartAsync(CancellationToken.None);

        var outbox = new RecordingGameCommandOutbox();
        var handler = new GameSecurityStatusCommandHandler(
            outbox,
            pipeline,
            NullLogger<SecurityStatusHandler>.Instance);

        var connection = new NetworkConnectionContext(
            new NetworkConnectionId("game:sec-1"),
            NetworkEndpointKind.Game,
            10011);
        var report = new SecurityStatusReport(
            new GameMessageMetadata(0x01, 0x0252, 0, 5),
            [0x01, 0x00, 0x00, 0x00, 10, 0, 0, 5]);

        var handled = await handler.HandleAsync(
            execution: null!,
            new GameSecurityStatusCommand(new NetworkDispatchContext(connection), report),
            CancellationToken.None);

        Assert.True(handled);
        var ack = Assert.Single(outbox.CmdMessages);
        Assert.IsType<SecurityStatusAcknowledgement>(ack);

        await worker.StopAsync(CancellationToken.None);

        var health = query.GetHealth();
        var stored = await query.QueryEventsAsync(new TelemetryEventQuery { MessageTypeCode = 0x0252 });
        Assert.True(
            stored.Count == 1,
            $"Expected 1 persisted 0x0252 event, got {stored.Count}. Health={health}");
        var secEvent = stored[0];
        Assert.Equal(TelemetryParseStatus.Parsed, secEvent.ParseStatus);
        Assert.Equal("protocol:security-status", secEvent.SourceTag);
        Assert.Contains("ip=10.0.0.5", secEvent.Summary);
    }

    private static GameClientFrameRequestInfo BuildFrame(byte selector, ushort type, ushort sequence, byte[] body)
    {
        var frame = new GameClientFrameRequestInfo();
        var header = new byte[GameClientFrameRequestInfo.HeaderLength];
        header[0] = selector;
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(1), type);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(3), (uint)(header.Length + body.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), sequence);
        Assert.True(frame.OnParsingHeader(header));
        Assert.True(frame.OnParsingBody(body));
        return frame;
    }

    private sealed class RecordingDispatcher : INetworkMessageDispatcher
    {
        public List<IClientNetworkMessage> Messages { get; } = [];

        public ValueTask DispatchAsync(NetworkDispatchContext context, IClientNetworkMessage message, CancellationToken cancellationToken)
        {
            Messages.Add(message);
            return ValueTask.CompletedTask;
        }
    }

    private sealed record GameplayProbeMessage(GameMessageMetadata Metadata) : IClientNetworkMessage
    {
        public ClientMessageType MessageType => ClientMessageType.GameExit;
    }

    private sealed class GameplayProbeDecoder : IGameMessageDecoder
    {
        public IClientNetworkMessage? Decode(GameMessageMetadata metadata, ReadOnlySpan<byte> body) =>
            new GameplayProbeMessage(metadata);
    }

    private sealed class RecordingGameCommandOutbox : IGameCommandOutbox
    {
        public List<IGameCmdMessage> CmdMessages { get; } = [];

        public ValueTask RegisterCmdAsync(NetworkConnectionId connectionId, IGameCmdMessage message, CancellationToken cancellationToken)
        {
            CmdMessages.Add(message);
            return ValueTask.CompletedTask;
        }

        public ValueTask RegisterNotiAsync(NetworkConnectionId connectionId, IGameNotiMessage message, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask RegisterBatchAsync(NetworkConnectionContext expectedConnection, IReadOnlyList<IGameServerMessage> messages, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;

        public ValueTask RegisterExplicitAsync(NetworkConnectionId requiredDirectConnectionId, GameExplicitMessageDelivery delivery, CancellationToken cancellationToken) =>
            ValueTask.CompletedTask;
    }

    public interface ISession : ITcpSession, ITcpSessionClient;

    public class Session : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_Id" => "telemetry-wire",
            "get_LocalEndPoint" or "get_RemoteEndPoint" => new IPEndPoint(IPAddress.Loopback, 10011),
            _ => throw new NotSupportedException(method.Name),
        };
    }
}
