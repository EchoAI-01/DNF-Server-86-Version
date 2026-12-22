using Dfo.Server.Abstractions.Timing;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Frozen;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;
using Dfo.Server.Telemetry.Ingress;
using Dfo.Server.Telemetry.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Dfo.Server.Telemetry.Processing;

/// <summary>
/// Background worker that drains raw telemetry envelopes in micro-batches, executes deferred payload
/// parsers with safe fallbacks, persists events and hourly rollups to SQLite, and runs TTL cleanup.
/// </summary>
internal sealed class TelemetryBackgroundService : BackgroundService
{
    private static readonly TimeSpan WriteFailureLogThrottle = TimeSpan.FromSeconds(30);

    private readonly GameTelemetryPipeline pipeline;
    private readonly FrozenDictionary<ClientMessageType, ITelemetryPayloadParser> parsers;
    private readonly TelemetrySqliteStore store;
    private readonly TelemetryOptions options;
    private readonly TimeProvider clock;
    private readonly ILogger<TelemetryBackgroundService> logger;

    private DateTimeOffset nextCleanupUtc;
    private long lastWriteFailureWarningUtcTicks;

    public TelemetryBackgroundService(
        GameTelemetryPipeline pipeline,
        IEnumerable<ITelemetryPayloadParser> parsers,
        TelemetrySqliteStore store,
        TelemetryOptions options,
        [FromKeyedServices(InfrastructureTime.Key)] TimeProvider clock,
        ILogger<TelemetryBackgroundService> logger)
    {
        ArgumentNullException.ThrowIfNull(pipeline);
        ArgumentNullException.ThrowIfNull(parsers);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(logger);

        this.pipeline = pipeline;
        this.store = store;
        this.options = options;
        this.clock = clock;
        this.logger = logger;

        var parserMap = new Dictionary<ClientMessageType, ITelemetryPayloadParser>();
        foreach (var parser in parsers)
        {
            if (!parserMap.TryAdd(parser.MessageType, parser))
            {
                throw new InvalidOperationException(
                    $"Telemetry payload parser for '{parser.MessageType}' was registered more than once.");
            }
        }

        this.parsers = parserMap.ToFrozenDictionary();
        this.nextCleanupUtc = clock.GetUtcNow().AddMinutes(options.CleanupIntervalMinutes);
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        if (options.Enabled)
        {
            store.Initialize();
        }

        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await base.StopAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // In .NET 10, BackgroundService starts ExecuteAsync asynchronously on the ThreadPool;
            // if StopAsync fires before ExecuteAsync enters its try/finally block, the task is
            // cancelled before running. Running an idempotent drain here guarantees no buffered
            // telemetry is lost and the SQLite pool is always released on shutdown.
            if (options.Enabled)
            {
                pipeline.CompleteIngress();
                if (ExecuteTask is null || ExecuteTask.IsCompleted)
                {
                    await DrainOnShutdownAsync(new List<RawTelemetryEnvelope>(options.BatchSize)).ConfigureAwait(false);
                }
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            return;
        }

        var batch = new List<RawTelemetryEnvelope>(options.BatchSize);
        var reader = pipeline.Reader;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (!await reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
                    {
                        break;
                    }

                    batch.Clear();
                    await CollectMicroBatchAsync(batch, stoppingToken).ConfigureAwait(false);
                    if (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }

                    if (batch.Count > 0)
                    {
                        using var writeCts = new CancellationTokenSource(
                            TimeSpan.FromMilliseconds(options.ShutdownDrainTimeoutMs));
                        await ProcessAndPersistBatchAsync(batch, writeCts.Token).ConfigureAwait(false);
                        batch.Clear();
                    }

                    await MaybeCleanupAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception error)
                {
                    // Telemetry must never crash the host via BackgroundServiceExceptionBehavior.StopHost.
                    batch.Clear();
                    pipeline.RecordWriteFailure();
                    store.RecordWriteError(error.Message);
                    LogThrottledWriteFailure(error, 0);
                    await DelayQuietlyAsync(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            pipeline.CompleteIngress();
            await DrainOnShutdownAsync(batch).ConfigureAwait(false);
        }
    }

    internal async ValueTask ProcessAndPersistBatchAsync(
        IReadOnlyList<RawTelemetryEnvelope> rawBatch,
        CancellationToken cancellationToken)
    {
        if (rawBatch.Count == 0)
        {
            return;
        }

        var prepared = new List<PreparedTelemetryEvent>(rawBatch.Count);
        foreach (var envelope in rawBatch)
        {
            prepared.Add(PrepareEvent(envelope));
        }

        try
        {
            await store.WriteBatchAsync(prepared, cancellationToken).ConfigureAwait(false);
            pipeline.RecordFlush(clock.GetUtcNow());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            pipeline.RecordWriteFailure();
            store.RecordWriteError(error.Message);
            LogThrottledWriteFailure(error, prepared.Count);
        }
    }

    internal PreparedTelemetryEvent PrepareEvent(RawTelemetryEnvelope envelope)
    {
        var metrics = new List<TelemetryMetricPoint>(4)
        {
            new("event_count", 1.0),
            new("body_bytes", envelope.OriginalBodyLength),
        };

        var rawHexLimit = Math.Max(0, envelope.RawHexCaptureBytes ?? options.DefaultRawHexCaptureBytes);
        TelemetryParseStatus status;
        var schemaVersion = 0;
        string? summary = null;
        string? payloadJson = null;
        string? parseError = null;
        string? rawHex = null;

        if (envelope.BodyTruncated)
        {
            status = TelemetryParseStatus.Truncated;
            summary = $"truncated={envelope.OriginalBodyLength}B->{envelope.Body.Length}B";
            parseError = $"Payload truncated from {envelope.OriginalBodyLength} bytes to {envelope.Body.Length} bytes.";
            rawHex = FormatBoundedHex(envelope.Body, rawHexLimit);
            metrics.Add(new TelemetryMetricPoint("truncated", 1.0));
        }
        else if (parsers.TryGetValue(envelope.MessageType, out var parser))
        {
            schemaVersion = parser.SchemaVersion;
            try
            {
                var outcome = parser.Parse(envelope.Body);
                status = outcome.Status;
                schemaVersion = outcome.SchemaVersion;
                summary = outcome.Summary;
                payloadJson = outcome.PayloadJson;
                parseError = outcome.ErrorMessage;

                if (status == TelemetryParseStatus.Parsed)
                {
                    if (outcome.Metrics.Count > 0)
                    {
                        metrics.AddRange(outcome.Metrics);
                    }

                    if (envelope.StorageMode == TelemetryStorageMode.RawAndParsed && envelope.Body.Length > 0)
                    {
                        rawHex = FormatBoundedHex(envelope.Body, rawHexLimit);
                    }
                }
                else
                {
                    rawHex = FormatBoundedHex(envelope.Body, rawHexLimit);
                    metrics.Add(new TelemetryMetricPoint("parse_failed", 1.0));
                }
            }
            catch (Exception error)
            {
                status = TelemetryParseStatus.ParseFailed;
                parseError = error.Message;
                rawHex = FormatBoundedHex(envelope.Body, rawHexLimit);
                metrics.Add(new TelemetryMetricPoint("parse_failed", 1.0));
                logger.LogDebug(
                    error,
                    "Telemetry parser {Parser} failed for {MessageType} ({BodyLength}B)",
                    parser.GetType().Name,
                    envelope.MessageType,
                    envelope.OriginalBodyLength);
            }
        }
        else
        {
            status = TelemetryParseStatus.Unparsed;
            summary = $"body={envelope.OriginalBodyLength}B";
            rawHex = FormatBoundedHex(envelope.Body, rawHexLimit);
        }

        pipeline.RecordProcessed(status);

        return new PreparedTelemetryEvent(
            ReceivedAtUtc: envelope.ReceivedAtUtc,
            Selector: envelope.Selector,
            MessageTypeCode: envelope.Type,
            MessageTypeName: envelope.MessageType.ToString(),
            Category: envelope.Category,
            StorageMode: envelope.StorageMode,
            ConnectionId: envelope.ConnectionId.Value,
            ListenerPort: envelope.ListenerPort,
            AccountId: envelope.AccountId,
            CharacterId: envelope.CharacterId,
            SessionState: envelope.SessionState,
            Sequence: envelope.Sequence,
            BodyLength: envelope.OriginalBodyLength,
            BodyTruncated: envelope.BodyTruncated,
            ParseStatus: status,
            SchemaVersion: schemaVersion,
            Summary: summary,
            PayloadJson: payloadJson,
            RawHex: rawHex,
            ParseError: parseError,
            SourceTag: envelope.SourceTag,
            Metrics: metrics);
    }

    private async ValueTask CollectMicroBatchAsync(List<RawTelemetryEnvelope> batch, CancellationToken stoppingToken)
    {
        var reader = pipeline.Reader;
        var deadline = clock.GetUtcNow().AddMilliseconds(options.FlushIntervalMs);

        while (batch.Count < options.BatchSize)
        {
            while (batch.Count < options.BatchSize && reader.TryRead(out var item))
            {
                batch.Add(item);
            }

            if (batch.Count >= options.BatchSize)
            {
                break;
            }

            var remaining = deadline - clock.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            using var timerCts = new CancellationTokenSource(remaining, clock);
            using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timerCts.Token);
            try
            {
                if (!await reader.WaitToReadAsync(delayCts.Token).ConfigureAwait(false))
                {
                    break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async ValueTask DrainOnShutdownAsync(List<RawTelemetryEnvelope> batch)
    {
        var reader = pipeline.Reader;
        using var drainCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(options.ShutdownDrainTimeoutMs));

        try
        {
            while (!drainCts.IsCancellationRequested)
            {
                while (batch.Count < options.BatchSize && reader.TryRead(out var item))
                {
                    batch.Add(item);
                }

                if (batch.Count == 0)
                {
                    break;
                }

                await ProcessAndPersistBatchAsync(batch, drainCts.Token).ConfigureAwait(false);
                batch.Clear();
            }
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning(
                "Telemetry shutdown drain timed out after {TimeoutMs}ms; remaining buffered telemetry was discarded.",
                options.ShutdownDrainTimeoutMs);
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Telemetry shutdown drain failed.");
        }
        finally
        {
            store.ReleaseConnectionPool();
        }
    }

    private async ValueTask MaybeCleanupAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        if (now < nextCleanupUtc)
        {
            return;
        }

        nextCleanupUtc = now.AddMinutes(options.CleanupIntervalMinutes);
        try
        {
            var (deletedEvents, deletedRollups) = await store.CleanupExpiredAsync(
                now,
                options.RawRetentionDays,
                options.RollupRetentionDays,
                cancellationToken).ConfigureAwait(false);
            pipeline.RecordCleanup(now);
            if (deletedEvents > 0 || deletedRollups > 0)
            {
                logger.LogInformation(
                    "Telemetry TTL cleanup removed {DeletedEvents} events and {DeletedRollups} hourly rollups.",
                    deletedEvents,
                    deletedRollups);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Telemetry TTL cleanup failed.");
        }
    }

    private void LogThrottledWriteFailure(Exception error, int batchCount)
    {
        var nowTicks = clock.GetUtcNow().UtcTicks;
        var previous = Interlocked.Read(ref lastWriteFailureWarningUtcTicks);
        if (nowTicks - previous < WriteFailureLogThrottle.Ticks)
        {
            return;
        }

        if (Interlocked.CompareExchange(ref lastWriteFailureWarningUtcTicks, nowTicks, previous) != previous)
        {
            return;
        }

        logger.LogWarning(
            error,
            "Telemetry SQLite batch write failed (batchSize={BatchSize}); continuing without interrupting gameplay.",
            batchCount);
    }

    private static async ValueTask DelayQuietlyAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown during backoff.
        }
    }

    private static string? FormatBoundedHex(byte[] body, int maxBytes)
    {
        if (body.Length == 0 || maxBytes <= 0)
        {
            return null;
        }

        var count = Math.Min(body.Length, maxBytes);
        return Convert.ToHexString(body.AsSpan(0, count));
    }
}
