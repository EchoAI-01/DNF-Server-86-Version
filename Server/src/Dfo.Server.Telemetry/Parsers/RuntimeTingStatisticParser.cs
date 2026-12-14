using System.Text.Json;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Telemetry.Parsers;

/// <summary>Parses CMD 0x02B3 <c>STATICS_RUNTIME_TING</c>: a single-byte runtime statistic.</summary>
internal sealed class RuntimeTingStatisticParser : ITelemetryPayloadParser
{
    public ClientMessageType MessageType => ClientMessageType.GameRuntimeTingStatistic;

    public int SchemaVersion => 1;

    public TelemetryParseOutcome Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != 1)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"STATICS_RUNTIME_TING requires exactly 1 body bytes; received '{body.Length}'.");
        }

        var value = body[0];
        var payloadJson = JsonSerializer.Serialize(new { value });
        TelemetryMetricPoint[] metrics = [new("ting_value", value)];
        return TelemetryParseOutcome.Parsed(SchemaVersion, $"value={value}", payloadJson, metrics);
    }
}
