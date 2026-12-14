using System.Buffers.Binary;
using System.Text.Json;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Telemetry.Parsers;

/// <summary>
/// Parses the fixed 39-byte CLIENT_SPEC_STATISTIC (0x00AB) telemetry body:
/// u8 trigger + u8 reported + u8 count(=4) + 4 x (u8 tag, u32 v1, u32 v2).
/// Layout is instruction-confirmed; see protocol/game/client-to-server/0x00AB.md.
/// </summary>
internal sealed class ClientSpecStatisticParser : ITelemetryPayloadParser
{
    public const int SlotCount = 4;
    public const int BodyLength = 3 + (SlotCount * 9);

    public ClientMessageType MessageType => ClientMessageType.GameClientSpecStatistic;

    public int SchemaVersion => 1;

    public TelemetryParseOutcome Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != BodyLength)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"CLIENT_SPEC_STATISTIC requires a {BodyLength}-byte body; received '{body.Length}' bytes.");
        }

        var triggerPath = body[0];
        var reportedFlag = body[1];
        var slotCount = body[2];
        if (slotCount != SlotCount)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"CLIENT_SPEC_STATISTIC declares '{slotCount}' slots; the protocol fixes the count at {SlotCount}.");
        }

        var values1 = new uint[SlotCount];
        var values2 = new uint[SlotCount];
        for (var index = 0; index < SlotCount; index++)
        {
            var offset = 3 + (index * 9);
            var tag = body[offset];
            if (tag != index)
            {
                return TelemetryParseOutcome.Failed(
                    SchemaVersion,
                    $"CLIENT_SPEC_STATISTIC slot '{index}' carries tag '{tag}'; tags are the sequential slot numbers 0..3.");
            }

            values1[index] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset + 1, 4));
            values2[index] = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(offset + 5, 4));
        }

        var cpuCores = values1[0] & 0x00FFFFFF;
        var cpuVendorBucket = values1[0] >> 24;
        var cpuClockBucket = values2[0];
        var gpuPciVendorId = values1[1];
        var gpuPciDeviceId = values2[1];
        var osKind = values1[2];
        var osServicePack = values2[2];
        var memoryRawV1 = values1[3];
        var memoryBucket = values2[3];

        var cpuVendor = TelemetryHardwareNames.VendorBucket(cpuVendorBucket);
        var clockLabel = TelemetryHardwareNames.ClockBucket(cpuClockBucket);
        var gpuPci = $"{gpuPciVendorId:X4}:{gpuPciDeviceId:X4}";
        var osName = TelemetryHardwareNames.OperatingSystemName(osKind);
        var memoryFloor = TelemetryHardwareNames.MemoryBucketFloor(memoryBucket);

        var summary =
            $"trigger={triggerPath} reported={reportedFlag} "
            + $"cpu=cores={cpuCores} vendor={cpuVendor} clock={clockLabel} "
            + $"gpu=pci={gpuPci} os={osName} sp={osServicePack} memory=bucket={memoryBucket} ({memoryFloor})";

        var payloadJson = JsonSerializer.Serialize(new
        {
            triggerPath,
            reportedFlag,
            cpu = new
            {
                cores = cpuCores,
                vendorBucket = cpuVendorBucket,
                vendor = cpuVendor,
                clockBucket = cpuClockBucket,
                clockRange = clockLabel,
            },
            gpu = new
            {
                pciVendorId = gpuPciVendorId,
                pciDeviceId = gpuPciDeviceId,
                pci = gpuPci,
            },
            os = new
            {
                kind = osKind,
                name = osName,
                servicePack = osServicePack,
            },
            memory = new
            {
                value1 = memoryRawV1,
                bucket = memoryBucket,
                range = memoryFloor,
            },
        });

        TelemetryMetricPoint[] metrics =
        [
            new("cpu_cores", cpuCores),
            new("cpu_clock_bucket", cpuClockBucket),
            new("memory_bucket", memoryBucket),
        ];

        return TelemetryParseOutcome.Parsed(SchemaVersion, summary, payloadJson, metrics);
    }
}
