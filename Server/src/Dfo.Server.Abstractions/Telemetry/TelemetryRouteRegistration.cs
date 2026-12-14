using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Abstractions.Telemetry;

/// <summary>
/// Declares a Game wire key owned by the standalone telemetry ingress rather than the gameplay CMD decoder registry.
/// </summary>
public sealed record TelemetryRouteRegistration(
    byte Selector,
    ushort Type,
    ClientMessageType MessageType,
    TelemetryCategory Category,
    TelemetryStorageMode StorageMode = TelemetryStorageMode.RawAndParsed,
    int? RawHexCaptureBytes = null)
{
    public static TelemetryRouteRegistration ForGameMessage(
        ClientMessageType messageType,
        TelemetryCategory category,
        TelemetryStorageMode storageMode = TelemetryStorageMode.RawAndParsed,
        int? rawHexCaptureBytes = null)
    {
        var raw = (int)messageType;
        var selector = checked((byte)(raw >> 16));
        var type = unchecked((ushort)(raw & 0xFFFF));
        return new TelemetryRouteRegistration(selector, type, messageType, category, storageMode, rawHexCaptureBytes);
    }
}
