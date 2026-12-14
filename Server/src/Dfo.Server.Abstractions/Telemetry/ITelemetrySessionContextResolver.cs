using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Abstractions.Telemetry;

public enum TelemetrySessionResolutionKind
{
    Accepted = 0,
    Blocked = 1,
    Superseded = 2,
}

public sealed record TelemetrySessionResolution(
    TelemetrySessionResolutionKind Kind,
    TelemetrySessionSnapshot? Snapshot)
{
    public static TelemetrySessionResolution Accepted(TelemetrySessionSnapshot snapshot) =>
        new(TelemetrySessionResolutionKind.Accepted, snapshot);

    public static TelemetrySessionResolution Blocked { get; } =
        new(TelemetrySessionResolutionKind.Blocked, null);

    public static TelemetrySessionResolution Superseded { get; } =
        new(TelemetrySessionResolutionKind.Superseded, null);
}

/// <summary>
/// Captures a read-only attribution snapshot for a connection at telemetry ingress while respecting
/// settlement blocks and superseded-session fences.
/// </summary>
public interface ITelemetrySessionContextResolver
{
    TelemetrySessionResolution Resolve(NetworkConnectionContext connection);
}
