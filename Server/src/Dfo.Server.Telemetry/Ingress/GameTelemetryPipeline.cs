using Dfo.Server.Abstractions.Timing;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Frozen;
using System.Threading.Channels;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Telemetry.Ingress;

/// <summary>
/// Non-blocking telemetry ingress and ambient collector backed by a bounded single-reader channel.
/// </summary>
internal sealed class GameTelemetryPipeline : IGameTelemetryIngress, ITelemetryCollector
{
    private static readonly TimeSpan DropWarningThrottle = TimeSpan.FromSeconds(30);

    private readonly TelemetryOptions options;
    private readonly FrozenDictionary<(byte Selector, ushort Type), TelemetryRouteRegistration> routes;
    private readonly ITelemetrySessionContextResolver sessionResolver;
    private readonly TimeProvider clock;
    private readonly ILogger<GameTelemetryPipeline> logger;
    private readonly Channel<RawTelemetryEnvelope> channel;

    private long totalAccepted;
    private long totalDropped;
    private long totalProcessed;
    private long totalParsed;
    private long totalUnparsed;
    private long totalParseFailed;
    private long totalTruncated;
    private long totalWriteFailures;
    private long lastDropWarningUtcTicks;
    private long lastFlushUtcTicks;
    private long lastCleanupUtcTicks;

    public GameTelemetryPipeline(
        TelemetryOptions options,
        IEnumerable<TelemetryRouteRegistration> routes,
        ITelemetrySessionContextResolver sessionResolver,
        [FromKeyedServices(InfrastructureTime.Key)] TimeProvider clock,
        ILogger<GameTelemetryPipeline> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(sessionResolver);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        this.options = options;
        this.sessionResolver = sessionResolver;
        this.clock = clock;
        this.logger = logger;

        var routeMap = new Dictionary<(byte Selector, ushort Type), TelemetryRouteRegistration>();
        foreach (var route in routes)
        {
            var key = (route.Selector, route.Type);
            if (!routeMap.TryAdd(key, route))
            {
                throw new InvalidOperationException(
                    $"Telemetry wire key 0x{route.Selector:X2}/0x{route.Type:X4} was registered more than once.");
            }
        }

        this.routes = routeMap.ToFrozenDictionary();
        // Use Wait mode with TryWrite-only producers: TryWrite never blocks and returns false
        // when full (whereas DropWrite silently drops while returning true, hiding drop counts).
        this.channel = Channel.CreateBounded<RawTelemetryEnvelope>(new BoundedChannelOptions(options.QueueCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    internal ChannelReader<RawTelemetryEnvelope> Reader => channel.Reader;

    public bool TryAccept(
        byte selector,
        ushort type,
        uint checksum,
        ushort sequence,
        long inboundOrdinal,
        bool sequenceIsFresh,
        ReadOnlySpan<byte> body,
        NetworkConnectionContext connection)
    {
        if (!routes.TryGetValue((selector, type), out var route))
        {
            return false;
        }

        if (!options.Enabled)
        {
            return true;
        }

        try
        {
            var resolution = sessionResolver.Resolve(connection);
            if (resolution.Kind != TelemetrySessionResolutionKind.Accepted || resolution.Snapshot is null)
            {
                return true;
            }

            Enqueue(
                route.Selector,
                route.Type,
                route.MessageType,
                route.Category,
                route.StorageMode,
                route.RawHexCaptureBytes,
                resolution.Snapshot,
                checksum,
                sequence,
                inboundOrdinal,
                sequenceIsFresh,
                body,
                sourceTag: "ingress");
        }
        catch (Exception error)
        {
            Interlocked.Increment(ref totalDropped);
            LogThrottledDropWarning(error, route.MessageType);
        }

        return true;
    }

    public bool TryRecord(
        ClientMessageType messageType,
        TelemetryCategory category,
        ReadOnlySpan<byte> body,
        NetworkConnectionContext connection,
        ushort sequence = 0,
        string? sourceTag = null)
    {
        if (!options.Enabled)
        {
            return false;
        }

        try
        {
            var resolution = sessionResolver.Resolve(connection);
            if (resolution.Kind != TelemetrySessionResolutionKind.Accepted || resolution.Snapshot is null)
            {
                return false;
            }

            var raw = (int)messageType;
            var selector = checked((byte)(raw >> 16));
            var type = unchecked((ushort)(raw & 0xFFFF));

            return Enqueue(
                selector,
                type,
                messageType,
                category,
                TelemetryStorageMode.RawAndParsed,
                rawHexCaptureBytes: null,
                resolution.Snapshot,
                checksum: 0,
                sequence: sequence,
                inboundOrdinal: 0,
                sequenceIsFresh: true,
                body: body,
                sourceTag: sourceTag ?? "collector");
        }
        catch (Exception error)
        {
            Interlocked.Increment(ref totalDropped);
            LogThrottledDropWarning(error, messageType);
            return false;
        }
    }

    internal void CompleteIngress() => channel.Writer.TryComplete();

    internal void RecordProcessed(TelemetryParseStatus status)
    {
        Interlocked.Increment(ref totalProcessed);
        switch (status)
        {
            case TelemetryParseStatus.Parsed:
                Interlocked.Increment(ref totalParsed);
                break;
            case TelemetryParseStatus.Unparsed:
                Interlocked.Increment(ref totalUnparsed);
                break;
            case TelemetryParseStatus.ParseFailed:
                Interlocked.Increment(ref totalParseFailed);
                break;
        }
    }

    internal void RecordFlush(DateTimeOffset flushedAtUtc) =>
        Interlocked.Exchange(ref lastFlushUtcTicks, flushedAtUtc.UtcTicks);

    internal void RecordCleanup(DateTimeOffset cleanedAtUtc) =>
        Interlocked.Exchange(ref lastCleanupUtcTicks, cleanedAtUtc.UtcTicks);

    internal void RecordWriteFailure() =>
        Interlocked.Increment(ref totalWriteFailures);

    internal TelemetryHealthSnapshot SnapshotHealth(bool storageAvailable, string databasePath, string? lastError)
    {
        var flushTicks = Interlocked.Read(ref lastFlushUtcTicks);
        var cleanupTicks = Interlocked.Read(ref lastCleanupUtcTicks);
        return new TelemetryHealthSnapshot(
            Enabled: options.Enabled,
            StorageAvailable: storageAvailable,
            DatabasePath: databasePath,
            QueueCapacity: options.QueueCapacity,
            CurrentQueueDepth: channel.Reader.CanCount ? channel.Reader.Count : 0,
            TotalAccepted: Interlocked.Read(ref totalAccepted),
            TotalDropped: Interlocked.Read(ref totalDropped),
            TotalProcessed: Interlocked.Read(ref totalProcessed),
            TotalParsed: Interlocked.Read(ref totalParsed),
            TotalUnparsed: Interlocked.Read(ref totalUnparsed),
            TotalParseFailed: Interlocked.Read(ref totalParseFailed),
            TotalTruncated: Interlocked.Read(ref totalTruncated),
            TotalWriteFailures: Interlocked.Read(ref totalWriteFailures),
            LastFlushUtc: flushTicks > 0 ? new DateTimeOffset(flushTicks, TimeSpan.Zero) : null,
            LastCleanupUtc: cleanupTicks > 0 ? new DateTimeOffset(cleanupTicks, TimeSpan.Zero) : null,
            LastError: lastError);
    }

    private bool Enqueue(
        byte selector,
        ushort type,
        ClientMessageType messageType,
        TelemetryCategory category,
        TelemetryStorageMode storageMode,
        int? rawHexCaptureBytes,
        TelemetrySessionSnapshot snapshot,
        uint checksum,
        ushort sequence,
        long inboundOrdinal,
        bool sequenceIsFresh,
        ReadOnlySpan<byte> body,
        string? sourceTag)
    {
        var originalLength = body.Length;
        var truncated = originalLength > options.MaxBodyBytes;
        var copyLength = truncated ? options.MaxBodyBytes : originalLength;
        var payload = copyLength == 0 ? Array.Empty<byte>() : body[..copyLength].ToArray();

        if (truncated)
        {
            Interlocked.Increment(ref totalTruncated);
        }

        var envelope = new RawTelemetryEnvelope(
            ReceivedAtUtc: snapshot.ReceivedAtUtc,
            Selector: selector,
            Type: type,
            MessageType: messageType,
            Category: category,
            StorageMode: storageMode,
            RawHexCaptureBytes: rawHexCaptureBytes,
            ConnectionId: snapshot.ConnectionId,
            ListenerPort: snapshot.ListenerPort,
            AccountId: snapshot.AccountId?.Value,
            CharacterId: snapshot.CharacterId?.Value,
            SessionState: snapshot.SessionState?.ToString(),
            Checksum: checksum,
            Sequence: sequence,
            InboundOrdinal: inboundOrdinal,
            SequenceIsFresh: sequenceIsFresh,
            Body: payload,
            OriginalBodyLength: originalLength,
            BodyTruncated: truncated,
            SourceTag: sourceTag);

        if (channel.Writer.TryWrite(envelope))
        {
            Interlocked.Increment(ref totalAccepted);
            return true;
        }

        Interlocked.Increment(ref totalDropped);
        LogThrottledDropWarning(error: null, messageType);
        return false;
    }

    private void LogThrottledDropWarning(Exception? error, ClientMessageType messageType)
    {
        var nowTicks = clock.GetUtcNow().UtcTicks;
        var previous = Interlocked.Read(ref lastDropWarningUtcTicks);
        if (nowTicks - previous < DropWarningThrottle.Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref lastDropWarningUtcTicks, nowTicks, previous) != previous)
        {
            return;
        }

        if (error is not null)
        {
            logger.LogWarning(
                error,
                "Telemetry ingress dropped message {MessageType}; totalDropped={TotalDropped}",
                messageType,
                Interlocked.Read(ref totalDropped));
        }
        else
        {
            logger.LogWarning(
                "Telemetry queue full (capacity={QueueCapacity}); dropping message {MessageType}; totalDropped={TotalDropped}",
                options.QueueCapacity,
                messageType,
                Interlocked.Read(ref totalDropped));
        }
    }
}
