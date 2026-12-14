using System.Buffers.Binary;
using System.Text.Json;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Telemetry.Parsers;

/// <summary>
/// Parses the CLIENT_SPEC_PROFILE (0x00C2) telemetry body:
/// a 25-byte A21 header, a fixed 336-byte table of 6 rows x (4 x u16 + 6 x (u32 + f32)),
/// then a u8 entry count followed by that many 3-byte entries.
/// Body length is <c>362 + 3 * count</c> with count in 0..6.
/// </summary>
internal sealed class ClientSpecProfileParser : ITelemetryPayloadParser
{
    public const int TableRowCount = 6;
    public const int TableRowWords = 4;
    public const int TableRowPairs = 6;
    public const int TableRowLength = (TableRowWords * 2) + (TableRowPairs * 8);
    public const int HeaderLength = 25;
    public const int TableLength = TableRowCount * TableRowLength;
    public const int MinimumBodyLength = HeaderLength + TableLength + 1;
    public const int EntryLength = 3;
    public const int MaximumEntryCount = 6;

    public ClientMessageType MessageType => ClientMessageType.GameClientSpecProfile;

    public int SchemaVersion => 1;

    public TelemetryParseOutcome Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length < MinimumBodyLength)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"CLIENT_SPEC_PROFILE requires at least {MinimumBodyLength} body bytes; received '{body.Length}'.");
        }

        var entryCount = body[MinimumBodyLength - 1];
        if (entryCount > MaximumEntryCount)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"CLIENT_SPEC_PROFILE declares '{entryCount}' entries; the client clamps the count to {MaximumEntryCount}.");
        }

        var expectedLength = MinimumBodyLength + (entryCount * EntryLength);
        if (body.Length != expectedLength)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"CLIENT_SPEC_PROFILE with '{entryCount}' entries requires a {expectedLength}-byte body; received '{body.Length}'.");
        }

        var cpuClockMhz = BinaryPrimitives.ReadUInt32LittleEndian(body[..4]);
        var cpuLogicalCores = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4, 2));
        var gpuPciVendorId = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6, 2));
        var gpuPciDeviceId = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8, 2));
        var normalizedVideoMemoryMb = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(10, 2));
        var normalizedTotalMemoryMb = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(12, 2));
        var osKind = body[14];
        var unknown15 = body[15];
        var directXVersion = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(16, 4));
        var unknown20 = body[20];
        var startLoadingSeconds = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(21, 2));
        var returnVillageSeconds = BinaryPrimitives.ReadInt16LittleEndian(body.Slice(23, 2));

        var populatedRows = 0;
        var tableRows = new object[TableRowCount];
        for (var row = 0; row < TableRowCount; row++)
        {
            var rowBody = body.Slice(HeaderLength + (row * TableRowLength), TableRowLength);
            var words = new ushort[TableRowWords];
            var rowPopulated = false;
            for (var word = 0; word < TableRowWords; word++)
            {
                var value = BinaryPrimitives.ReadUInt16LittleEndian(rowBody.Slice(word * 2, 2));
                words[word] = value;
                if (value != 0)
                {
                    rowPopulated = true;
                }
            }

            var pairs = new object[TableRowPairs];
            for (var pair = 0; pair < TableRowPairs; pair++)
            {
                var pairBody = rowBody.Slice((TableRowWords * 2) + (pair * 8), 8);
                var integer = BinaryPrimitives.ReadUInt32LittleEndian(pairBody[..4]);
                var real = BinaryPrimitives.ReadSingleLittleEndian(pairBody[4..]);
                if (integer != 0 || real != 0f)
                {
                    rowPopulated = true;
                }

                // Guard against non-finite IEEE-754 floats before JSON serialization.
                pairs[pair] = new
                {
                    integer,
                    real = float.IsFinite(real) ? (float?)real : null,
                };
            }

            if (rowPopulated)
            {
                populatedRows++;
            }

            tableRows[row] = new { words, pairs };
        }

        var entries = new object[entryCount];
        var entrySummaryParts = new string[entryCount];
        for (var index = 0; index < entryCount; index++)
        {
            var entryBody = body.Slice(MinimumBodyLength + (index * EntryLength), EntryLength);
            var kind = entryBody[0];
            var value = BinaryPrimitives.ReadUInt16LittleEndian(entryBody[1..]);
            entries[index] = new { kind, value };
            entrySummaryParts[index] = $"{kind}:{value}";
        }

        var osName = TelemetryHardwareNames.OperatingSystemName(osKind);
        var dxName = TelemetryHardwareNames.DirectXVersion(directXVersion);
        var gpuPci = $"{gpuPciVendorId:X4}:{gpuPciDeviceId:X4}";
        var tableSummary = populatedRows == 0
            ? $"{TableRowCount}rows all-zero"
            : $"{TableRowCount}rows {populatedRows}populated";
        var entriesSummary = entryCount == 0 ? "none" : string.Join(",", entrySummaryParts);

        var summary =
            $"cpu=cores={cpuLogicalCores} clock={cpuClockMhz}MHz gpu=pci={gpuPci} os={osName} "
            + $"normalized=video={normalizedVideoMemoryMb}MB total={normalizedTotalMemoryMb}MB "
            + $"directX={dxName} startLoading={(startLoadingSeconds < 0 ? "unmeasured" : $"{startLoadingSeconds}s")} "
            + $"returnVillage={(returnVillageSeconds < 0 ? "unmeasured" : $"{returnVillageSeconds}s")} "
            + $"table={tableSummary} entries={entriesSummary}";

        var payloadJson = JsonSerializer.Serialize(new
        {
            cpuClockMhz,
            cpuLogicalCores,
            gpuPciVendorId,
            gpuPciDeviceId,
            gpuPci,
            normalizedVideoMemoryMb,
            normalizedTotalMemoryMb,
            operatingSystemKind = osKind,
            operatingSystem = osName,
            unknown15,
            directXVersion,
            directX = dxName,
            unknown20,
            startLoadingSeconds,
            returnVillageSeconds,
            populatedTableRows = populatedRows,
            table = populatedRows > 0 ? tableRows : null,
            entries,
        });

        var metrics = new List<TelemetryMetricPoint>(8)
        {
            new("cpu_cores", cpuLogicalCores),
            new("cpu_clock_mhz", cpuClockMhz),
            new("normalized_video_memory_mb", normalizedVideoMemoryMb),
            new("normalized_total_memory_mb", normalizedTotalMemoryMb),
            new("populated_table_rows", populatedRows),
            new("entry_count", entryCount),
        };
        if (startLoadingSeconds >= 0)
        {
            metrics.Add(new("start_loading_seconds", startLoadingSeconds));
        }

        if (returnVillageSeconds >= 0)
        {
            metrics.Add(new("return_village_seconds", returnVillageSeconds));
        }

        return TelemetryParseOutcome.Parsed(SchemaVersion, summary, payloadJson, metrics);
    }
}
