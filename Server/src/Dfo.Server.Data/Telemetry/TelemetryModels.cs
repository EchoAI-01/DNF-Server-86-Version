using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.OnlineUsers;

namespace Dfo.Server.Data.Telemetry;

/// <summary>High-level classification for client telemetry reports.</summary>
public enum TelemetryCategory
{
    Hardware = 1,
    Performance = 2,
    Network = 3,
    Behavior = 4,
    Security = 5,
    Runtime = 6,
    Diagnostic = 7,
}

/// <summary>Outcome of parsing a captured telemetry payload in the background pipeline.</summary>
public enum TelemetryParseStatus
{
    Unparsed = 0,
    Parsed = 1,
    ParseFailed = 2,
    Truncated = 3,
}

/// <summary>Controls how a telemetry route persists raw payloads and parsed details.</summary>
public enum TelemetryStorageMode
{
    /// <summary>Persist parsed payload JSON, truncated raw hex (when unparsed or failed), and hourly rollups.</summary>
    RawAndParsed = 0,

    /// <summary>Persist parsed payload JSON and hourly rollups; only retain raw hex when parsing fails.</summary>
    ParsedOnly = 1,

    /// <summary>Persist hourly rollups only, omitting per-event rows unless parsing fails.</summary>
    AggregateOnly = 2,
}

/// <summary>Point-in-time attribution snapshot captured synchronously on packet arrival.</summary>
public sealed record TelemetrySessionSnapshot(
    DateTimeOffset ReceivedAtUtc,
    NetworkConnectionId ConnectionId,
    int ListenerPort,
    AccountId? AccountId,
    CharacterId? CharacterId,
    OnlineUserState? SessionState);

/// <summary>A single numeric metric emitted by a payload parser for hourly aggregation.</summary>
public sealed record TelemetryMetricPoint(string Name, double Value);

/// <summary>A persisted telemetry event row returned by read-only queries.</summary>
public sealed record TelemetryEventRecord(
    long Id,
    DateTimeOffset ReceivedAtUtc,
    byte Selector,
    ushort MessageTypeCode,
    string MessageTypeName,
    TelemetryCategory Category,
    string ConnectionId,
    int ListenerPort,
    long? AccountId,
    long? CharacterId,
    string? SessionState,
    ushort Sequence,
    int BodyLength,
    bool BodyTruncated,
    TelemetryParseStatus ParseStatus,
    int SchemaVersion,
    string? Summary,
    string? PayloadJson,
    string? RawHex,
    string? ParseError,
    string? SourceTag);

/// <summary>An hourly aggregated metric bucket persisted in the telemetry store.</summary>
public sealed record TelemetryHourlyRollupRecord(
    DateTimeOffset BucketStartUtc,
    ushort MessageTypeCode,
    string MessageTypeName,
    TelemetryCategory Category,
    string MetricName,
    long SampleCount,
    double SumValue,
    double MinValue,
    double MaxValue);

/// <summary>Read-only query filter for telemetry events.</summary>
public sealed record TelemetryEventQuery(
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    ushort? MessageTypeCode = null,
    TelemetryCategory? Category = null,
    long? AccountId = null,
    long? CharacterId = null,
    TelemetryParseStatus? ParseStatus = null,
    int Limit = 100,
    int Offset = 0);

/// <summary>Read-only query filter for hourly aggregated telemetry metrics.</summary>
public sealed record TelemetryRollupQuery(
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    ushort? MessageTypeCode = null,
    TelemetryCategory? Category = null,
    string? MetricName = null,
    int Limit = 200);

/// <summary>Runtime health and backpressure counters for the telemetry pipeline.</summary>
public sealed record TelemetryHealthSnapshot(
    bool Enabled,
    bool StorageAvailable,
    string DatabasePath,
    int QueueCapacity,
    int CurrentQueueDepth,
    long TotalAccepted,
    long TotalDropped,
    long TotalProcessed,
    long TotalParsed,
    long TotalUnparsed,
    long TotalParseFailed,
    long TotalTruncated,
    long TotalWriteFailures,
    DateTimeOffset? LastFlushUtc,
    DateTimeOffset? LastCleanupUtc,
    string? LastError);
