using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Abstractions.Telemetry;

/// <summary>Result produced by an <see cref="ITelemetryPayloadParser"/>.</summary>
public sealed record TelemetryParseOutcome(
    TelemetryParseStatus Status,
    int SchemaVersion,
    string? Summary,
    string? PayloadJson,
    IReadOnlyList<TelemetryMetricPoint> Metrics,
    string? ErrorMessage = null)
{
    public static TelemetryParseOutcome Parsed(
        int schemaVersion,
        string summary,
        string payloadJson,
        IReadOnlyList<TelemetryMetricPoint>? metrics = null) =>
        new(
            TelemetryParseStatus.Parsed,
            schemaVersion,
            summary,
            payloadJson,
            metrics ?? Array.Empty<TelemetryMetricPoint>());

    public static TelemetryParseOutcome Failed(int schemaVersion, string errorMessage) =>
        new(
            TelemetryParseStatus.ParseFailed,
            schemaVersion,
            null,
            null,
            Array.Empty<TelemetryMetricPoint>(),
            errorMessage);
}

/// <summary>
/// Parses a specific telemetry protocol's payload body on the background worker thread.
/// </summary>
public interface ITelemetryPayloadParser
{
    ClientMessageType MessageType { get; }

    int SchemaVersion { get; }

    TelemetryParseOutcome Parse(ReadOnlySpan<byte> body);
}
