using System.Buffers.Binary;
using System.Text.Json;
using Dfo.Server.Abstractions.Telemetry;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;

namespace Dfo.Server.Telemetry.Parsers;

/// <summary>
/// Parses the fixed 16-byte CLIENT_HARDWARE_DETAIL (0x01DD) telemetry body:
/// u8 vendorBucket + u8 cores + u32 clockMhz + u16 memoryMb + u16 gpuVendor + u16 gpuDevice
/// + u16 videoMemoryMb + u8 osKind + u8 osBitness.
/// Layout is instruction-confirmed; see protocol/game/client-to-server/0x01DD.md.
/// </summary>
internal sealed class ClientHardwareDetailParser : ITelemetryPayloadParser
{
    public const int BodyLength = 16;

    public ClientMessageType MessageType => ClientMessageType.GameClientHardwareDetail;

    public int SchemaVersion => 1;

    public TelemetryParseOutcome Parse(ReadOnlySpan<byte> body)
    {
        if (body.Length != BodyLength)
        {
            return TelemetryParseOutcome.Failed(
                SchemaVersion,
                $"CLIENT_HARDWARE_DETAIL requires a {BodyLength}-byte body; received '{body.Length}' bytes.");
        }

        var cpuVendorBucket = body[0];
        var cpuLogicalCores = body[1];
        var cpuClockMhz = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(2, 4));
        var totalMemoryMb = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(6, 2));
        var gpuPciVendorId = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8, 2));
        var gpuPciDeviceId = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(10, 2));
        var videoMemoryMb = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(12, 2));
        var osKind = body[14];
        var osBitness = body[15];

        var vendorName = TelemetryHardwareNames.VendorBucket(cpuVendorBucket);
        var osName = TelemetryHardwareNames.OperatingSystemName(osKind);
        var bitnessName = TelemetryHardwareNames.Bitness(osBitness);
        var gpuPci = $"{gpuPciVendorId:X4}:{gpuPciDeviceId:X4}";

        var summary =
            $"cpu=cores={cpuLogicalCores} vendor={vendorName} clock={cpuClockMhz}MHz "
            + $"gpu=pci={gpuPci} video={videoMemoryMb}MB "
            + $"os={osName} bitness={bitnessName} memory={totalMemoryMb}MB";

        var payloadJson = JsonSerializer.Serialize(new
        {
            cpuVendorBucket,
            cpuVendor = vendorName,
            cpuLogicalCores,
            cpuClockMhz,
            totalMemoryMb,
            gpuPciVendorId,
            gpuPciDeviceId,
            gpuPci,
            videoMemoryMb,
            operatingSystemKind = osKind,
            operatingSystem = osName,
            operatingSystemBitness = osBitness,
            bitness = bitnessName,
        });

        TelemetryMetricPoint[] metrics =
        [
            new("cpu_cores", cpuLogicalCores),
            new("cpu_clock_mhz", cpuClockMhz),
            new("total_memory_mb", totalMemoryMb),
            new("video_memory_mb", videoMemoryMb),
        ];

        return TelemetryParseOutcome.Parsed(SchemaVersion, summary, payloadJson, metrics);
    }
}
