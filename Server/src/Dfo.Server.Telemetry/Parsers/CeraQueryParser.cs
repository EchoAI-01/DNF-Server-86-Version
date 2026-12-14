using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Telemetry.Parsers;

/// <summary>Parses CMD 0x003F <c>CERA</c>: an empty map-entry report body.</summary>
internal sealed class CeraQueryParser : ITelemetryPayloadParser
{
    public ClientMessageType MessageType => ClientMessageType.GameCeraQuery;

    public int SchemaVersion => 1;

    public TelemetryParseOutcome Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 0)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"CERA requires exactly 0 body bytes; received '{body.Length}'.");
        }

        return TelemetryParseOutcome.Parsed(SchemaVersion, "empty", "{}");
    }
}
