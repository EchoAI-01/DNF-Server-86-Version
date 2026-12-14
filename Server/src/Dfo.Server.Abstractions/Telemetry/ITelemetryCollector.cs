using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Abstractions.Telemetry;

/// <summary>
/// Non-blocking ambient telemetry sink for protocol handlers that still live in the gameplay pipeline
/// (for example, reports that require a protocol ACK such as <c>0x0252 SECURITY_STATUS</c>).
/// </summary>
public interface ITelemetryCollector
{
    bool TryRecord(
        ClientMessageType messageType,
        TelemetryCategory category,
        ReadOnlySpan<byte> body,
        NetworkConnectionContext connection,
        ushort sequence = 0,
        string? sourceTag = null);
}

/// <summary>Fallback collector used when the telemetry module is not composed (e.g. isolated protocol tests).</summary>
public sealed class NoOpTelemetryCollector : ITelemetryCollector
{
    public bool TryRecord(
        ClientMessageType messageType,
        TelemetryCategory category,
        ReadOnlySpan<byte> body,
        NetworkConnectionContext connection,
        ushort sequence = 0,
        string? sourceTag = null) => false;
}
