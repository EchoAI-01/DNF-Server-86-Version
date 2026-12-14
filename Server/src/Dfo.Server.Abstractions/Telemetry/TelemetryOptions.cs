namespace Dfo.Server.Abstractions.Telemetry;

/// <summary>Configuration options for the standalone client telemetry subsystem.</summary>
public sealed class TelemetryOptions
{
    public const string SectionName = "Telemetry";

    public bool Enabled { get; init; } = true;

    /// <summary>
    /// Path to the independent telemetry SQLite database. When empty, resolves to
    /// <c>dfo-telemetry.db</c> alongside <c>Database:Path</c>.
    /// </summary>
    public string DatabasePath { get; init; } = string.Empty;

    /// <summary>Bounded in-memory ingress queue capacity; overflow drops newest telemetry packets.</summary>
    public int QueueCapacity { get; init; } = 8192;

    /// <summary>Maximum number of telemetry envelopes written in a single SQLite batch transaction.</summary>
    public int BatchSize { get; init; } = 200;

    /// <summary>Maximum delay in milliseconds before flushing a partial batch.</summary>
    public int FlushIntervalMs { get; init; } = 2000;

    /// <summary>Maximum payload bytes copied at ingress; larger payloads are safely truncated.</summary>
    public int MaxBodyBytes { get; init; } = 16384;

    /// <summary>Default maximum raw hex bytes stored for unparsed or failed payloads.</summary>
    public int DefaultRawHexCaptureBytes { get; init; } = 256;

    /// <summary>Retention window in days for raw <c>telemetry_events</c> rows.</summary>
    public int RawRetentionDays { get; init; } = 14;

    /// <summary>Retention window in days for <c>telemetry_hourly_rollups</c> rows.</summary>
    public int RollupRetentionDays { get; init; } = 90;

    /// <summary>Interval in minutes between periodic TTL cleanup sweeps.</summary>
    public int CleanupIntervalMinutes { get; init; } = 60;

    /// <summary>Maximum time in milliseconds to drain queued telemetry events during graceful shutdown.</summary>
    public int ShutdownDrainTimeoutMs { get; init; } = 3000;

    /// <summary>
    /// When true, a telemetry database file with a mismatched schema version or corruption is archived
    /// and recreated automatically so telemetry never prevents the game server from starting.
    /// </summary>
    public bool ResetOnSchemaMismatch { get; init; } = true;
}
