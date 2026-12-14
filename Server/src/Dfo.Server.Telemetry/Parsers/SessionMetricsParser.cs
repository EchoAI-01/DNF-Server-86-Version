using System.Buffers.Binary;
using System.Text.Json;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Telemetry.Parsers;

/// <summary>
/// Parses the SESSION_METRICS (0x00FA) telemetry body: eight <c>{u16 tag, u32 mean}</c> sections
/// (A21 tags 0..6 and 9), followed by two counted sections (tags 7 and 8), each containing 9-byte records.
/// Body length is <c>56 + 9 * (count7 + count8)</c>.
/// </summary>
internal sealed class SessionMetricsParser : ITelemetryPayloadParser
{
    public static ReadOnlySpan<ushort> MeanTags => [0, 1, 2, 3, 4, 5, 6, 9];

    public const int MeanCount = 8;
    public const int MeanLength = 6;
    public const int RecordLength = 9;
    private const int SectionHeaderLength = 4;
    public const int MinimumBodyLength = (MeanCount * MeanLength) + (2 * SectionHeaderLength);
    public const ushort FirstCountedSectionTag = 7;
    public const ushort SecondCountedSectionTag = 8;

    public ClientMessageType MessageType => ClientMessageType.GameSessionMetrics;

    public int SchemaVersion => 1;

    public TelemetryParseOutcome Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length < MinimumBodyLength)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"SESSION_METRICS requires at least {MinimumBodyLength} body bytes; received '{body.Length}'.");
        }

        var means = new (ushort Tag, uint Mean)[MeanCount];
        for (var index = 0; index < MeanCount; index++)
        {
            var section = body.Slice(index * MeanLength, MeanLength);
            var tag = BinaryPrimitives.ReadUInt16LittleEndian(section);
            if (tag != MeanTags[index])
            {
                return TelemetryParseOutcome.Failed(
                    SchemaVersion,
                    $"SESSION_METRICS mean section {index} declares tag '{tag}'; the client writes '{MeanTags[index]}' there.");
            }

            means[index] = (tag, BinaryPrimitives.ReadUInt32LittleEndian(section[2..]));
        }

        var offset = MeanCount * MeanLength;
        if (!TryReadCountedSection(body, ref offset, FirstCountedSectionTag, out var section7, out var section7Error))
        {
            return TelemetryParseOutcome.Failed(SchemaVersion, section7Error!);
        }

        if (!TryReadCountedSection(body, ref offset, SecondCountedSectionTag, out var section8, out var section8Error))
        {
            return TelemetryParseOutcome.Failed(SchemaVersion, section8Error!);
        }

        if (offset != body.Length)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"SESSION_METRICS declares {offset} body bytes; received '{body.Length}'.");
        }

        var meansSummary = means.All(m => m.Mean == 0)
            ? $"{means.Length}tags nothing-sampled"
            : string.Join(",", means.Select(m => $"{m.Tag}:{(m.Mean == 0 ? "-" : m.Mean.ToString())}"));

        var summary = $"means={meansSummary} section7={section7.Length} section8={section8.Length}";

        var payloadJson = JsonSerializer.Serialize(new
        {
            means = means.Select(m => new { tag = m.Tag, mean = m.Mean }).ToArray(),
            section7 = section7.Select(r => new
            {
                word0 = r.Word0,
                byte2 = r.Byte2,
                word3 = r.Word3,
                word5 = r.Word5,
                word7 = r.Word7,
            }).ToArray(),
            section8 = section8.Select(r => new
            {
                word0 = r.Word0,
                byte2 = r.Byte2,
                word3 = r.Word3,
                word5 = r.Word5,
                word7 = r.Word7,
            }).ToArray(),
        });

        var metrics = new List<TelemetryMetricPoint>(MeanCount + 2)
        {
            new("section7_count", section7.Length),
            new("section8_count", section8.Length),
        };
        foreach (var (tag, mean) in means)
        {
            if (mean > 0)
            {
                metrics.Add(new($"mean_tag_{tag}", mean));
            }
        }

        return TelemetryParseOutcome.Parsed(SchemaVersion, summary, payloadJson, metrics);
    }

    private static bool TryReadCountedSection(
        ReadOnlySpan<byte> body,
        ref int offset,
        ushort expectedTag,
        out SessionRecord[] records,
        out string? error)
    {
        var tag = BinaryPrimitives.ReadUInt16LittleEndian(body[offset..]);
        if (tag != expectedTag)
        {
            records = Array.Empty<SessionRecord>();
            error = $"SESSION_METRICS expected counted section tag '{expectedTag}'; received '{tag}'.";
            return false;
        }

        var count = BinaryPrimitives.ReadUInt16LittleEndian(body[(offset + 2)..]);
        offset += SectionHeaderLength;

        var required = count * RecordLength;
        if (body.Length - offset < required)
        {
            records = Array.Empty<SessionRecord>();
            error = $"SESSION_METRICS section '{expectedTag}' declares '{count}' records needing {required} bytes; only {body.Length - offset} remain.";
            return false;
        }

        records = new SessionRecord[count];
        for (var index = 0; index < count; index++)
        {
            var record = body.Slice(offset + (index * RecordLength), RecordLength);
            records[index] = new SessionRecord(
                BinaryPrimitives.ReadUInt16LittleEndian(record),
                record[2],
                BinaryPrimitives.ReadUInt16LittleEndian(record[3..]),
                BinaryPrimitives.ReadUInt16LittleEndian(record[5..]),
                BinaryPrimitives.ReadUInt16LittleEndian(record[7..]));
        }

        offset += required;
        error = null;
        return true;
    }

    private readonly record struct SessionRecord(
        ushort Word0,
        byte Byte2,
        ushort Word3,
        ushort Word5,
        ushort Word7);
}
