using Dfo.Server.Data.Networking;

namespace Dfo.Server.Abstractions.Telemetry;

/// <summary>
/// Non-blocking ingress seam invoked by <c>GameNetworkPlugin</c> before gameplay decoding.
/// </summary>
/// <remarks>
/// Returning <see langword="true"/> indicates that the wire key belongs to the telemetry subsystem
/// (even when telemetry is disabled, the session is fenced, or the queue is full), so the frame must
/// not fall through to the gameplay decoder or log an unhandled-frame warning.
/// </remarks>
public interface IGameTelemetryIngress
{
    bool TryAccept(
        byte selector,
        ushort type,
        uint checksum,
        ushort sequence,
        long inboundOrdinal,
        bool sequenceIsFresh,
        ReadOnlySpan<byte> body,
        NetworkConnectionContext connection);
}

/// <summary>Fallback ingress used when the telemetry module is not composed (e.g. isolated networking tests).</summary>
public sealed class NoOpGameTelemetryIngress : IGameTelemetryIngress
{
    public bool TryAccept(
        byte selector,
        ushort type,
        uint checksum,
        ushort sequence,
        long inboundOrdinal,
        bool sequenceIsFresh,
        ReadOnlySpan<byte> body,
        NetworkConnectionContext connection) => false;
}
