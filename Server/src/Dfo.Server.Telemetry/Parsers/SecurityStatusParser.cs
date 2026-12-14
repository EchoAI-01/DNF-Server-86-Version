using System.Buffers.Binary;
using System.Text.Json;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;

namespace Dfo.Server.Telemetry.Parsers;

/// <summary>
/// Parses CMD 0x0252 <c>SECURITY_STATUS</c> payloads recorded via <see cref="ITelemetryCollector"/>
/// from the gameplay ACK handler. Observed A21 bodies are at least 8 bytes.
/// </summary>
internal sealed class SecurityStatusParser : ITelemetryPayloadParser
{
    public const int MinimumBodyLength = 8;

    public ClientMessageType MessageType => ClientMessageType.GameSecurityStatus;

    public int SchemaVersion => 1;

    public TelemetryParseOutcome Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length < MinimumBodyLength)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"SECURITY_STATUS requires at least {MinimumBodyLength} body bytes; received '{body.Length}'.");
        }

        var flags = BinaryPrimitives.ReadUInt32LittleEndian(body[..4]);
        var addressWord = BinaryPrimitives.ReadUInt32BigEndian(body.Slice(4, 4));
        var ipv4 = $"{body[4]}.{body[5]}.{body[6]}.{body[7]}";
        var summary = $"flags=0x{flags:X8} ip={ipv4} bytes={body.Length}";
        var payloadJson = JsonSerializer.Serialize(new
        {
            flags,
            flagsHex = $"0x{flags:X8}",
            addressWord,
            ipv4,
            bodyLength = body.Length,
        });

        return TelemetryParseOutcome.Parsed(SchemaVersion, summary, payloadJson);
    }
}
