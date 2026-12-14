using System.Buffers.Binary;
using System.Text.Json;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Telemetry;
using Dfo.Server.Telemetry.Parsers;

namespace Dfo.Server.Telemetry.Tests;

[Trait("Category", "Unit")]
public sealed class TelemetryPayloadParserTests
{
    // Real captured 0x01DD body (protocol record E-001, 2026-08-14 Windows client).
    private static readonly byte[] ObservedHardwareDetailBody =
    [
        0x00,
        0x0C,
        0x33, 0x0A, 0x00, 0x00,
        0xEB, 0x3E,
        0x86, 0x80,
        0xA8, 0xA7,
        0xFD, 0x0F,
        0x0E,
        0x02,
    ];

    // Real captured 0x00AB body (protocol record E-001, 2026-08-13 Windows client).
    private static readonly byte[] ObservedSpecStatisticBody =
    [
        0x80, 0x00, 0x04,
        0x00, 0x0C, 0x00, 0x00, 0x00, 0x03, 0x00, 0x00, 0x00,
        0x01, 0x86, 0x80, 0x00, 0x00, 0xA8, 0xA7, 0x00, 0x00,
        0x02, 0x0E, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x03, 0x00, 0x00, 0x00, 0x00, 0x07, 0x00, 0x00, 0x00,
    ];

    // Real captured A21 0x00FA body (56 bytes, 8 means ending in tag 9, empty sections 7 and 8).
    private static readonly byte[] CapturedA21SessionMetricsBody =
    [
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x01, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x02, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x03, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x04, 0x00, 0x6E, 0x01, 0x00, 0x00,
        0x05, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x06, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x09, 0x00, 0x16, 0xEE, 0x00, 0x00,
        0x07, 0x00, 0x00, 0x00,
        0x08, 0x00, 0x00, 0x00,
    ];

    #region ClientHardwareDetailParser (0x01DD)

    [Fact]
    public void ClientHardwareDetail_ParsesObservedBodyLosslessly()
    {
        var parser = new ClientHardwareDetailParser();

        var outcome = parser.Parse(ObservedHardwareDetailBody);

        Assert.Equal(ClientMessageType.GameClientHardwareDetail, parser.MessageType);
        Assert.Equal(TelemetryParseStatus.Parsed, outcome.Status);
        Assert.Equal(1, outcome.SchemaVersion);
        Assert.Contains("cores=12", outcome.Summary);
        Assert.Contains("vendor=Intel", outcome.Summary);
        Assert.Contains("8086:A7A8", outcome.Summary);
        Assert.Contains("Windows10/11", outcome.Summary);
        Assert.Contains("bitness=64", outcome.Summary);

        using var doc = JsonDocument.Parse(outcome.PayloadJson!);
        var root = doc.RootElement;
        Assert.Equal(0, root.GetProperty("cpuVendorBucket").GetInt32());
        Assert.Equal(12, root.GetProperty("cpuLogicalCores").GetInt32());
        Assert.Equal(2611u, root.GetProperty("cpuClockMhz").GetUInt32());
        Assert.Equal(16107, root.GetProperty("totalMemoryMb").GetInt32());
        Assert.Equal(0x8086, root.GetProperty("gpuPciVendorId").GetInt32());
        Assert.Equal(0xA7A8, root.GetProperty("gpuPciDeviceId").GetInt32());
        Assert.Equal(4093, root.GetProperty("videoMemoryMb").GetInt32());
        Assert.Equal(14, root.GetProperty("operatingSystemKind").GetInt32());
        Assert.Equal(2, root.GetProperty("operatingSystemBitness").GetInt32());

        Assert.Contains(outcome.Metrics, m => m.Name == "cpu_cores" && m.Value == 12);
        Assert.Contains(outcome.Metrics, m => m.Name == "cpu_clock_mhz" && m.Value == 2611);
        Assert.Contains(outcome.Metrics, m => m.Name == "total_memory_mb" && m.Value == 16107);
        Assert.Contains(outcome.Metrics, m => m.Name == "video_memory_mb" && m.Value == 4093);
    }

    [Fact]
    public void ClientHardwareDetail_ReadsLittleEndianFieldsAndAcceptsExtremes()
    {
        var parser = new ClientHardwareDetailParser();
        byte[] distinct =
        [
            0x02, 0xFF, 0x78, 0x56, 0x34, 0x12,
            0x34, 0x12, 0x02, 0x10, 0x04, 0x30, 0x06, 0x50,
            0x07, 0x01,
        ];

        var outcome = parser.Parse(distinct);
        Assert.Equal(TelemetryParseStatus.Parsed, outcome.Status);
        using (var doc = JsonDocument.Parse(outcome.PayloadJson!))
        {
            Assert.Equal(0x12345678u, doc.RootElement.GetProperty("cpuClockMhz").GetUInt32());
            Assert.Equal(0x1234, doc.RootElement.GetProperty("totalMemoryMb").GetInt32());
            Assert.Equal("1002:3004", doc.RootElement.GetProperty("gpuPci").GetString());
            Assert.Equal(0x5006, doc.RootElement.GetProperty("videoMemoryMb").GetInt32());
        }

        // All-zero and all-0xFF probe boundaries must also parse without failing.
        Assert.Equal(TelemetryParseStatus.Parsed, parser.Parse(new byte[16]).Status);
        Assert.Equal(TelemetryParseStatus.Parsed, parser.Parse(Enumerable.Repeat((byte)0xFF, 16).ToArray()).Status);
    }

    [Fact]
    public void ClientHardwareDetail_RejectsNonSixteenByteBodies()
    {
        var parser = new ClientHardwareDetailParser();

        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse([]).Status);
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(ObservedHardwareDetailBody.AsSpan(0, 15)).Status);
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse([.. ObservedHardwareDetailBody, 0x00]).Status);
    }

    #endregion

    #region ClientSpecStatisticParser (0x00AB)

    [Fact]
    public void ClientSpecStatistic_ParsesObservedBodyAndVendorBucket()
    {
        var parser = new ClientSpecStatisticParser();

        var outcome = parser.Parse(ObservedSpecStatisticBody);
        Assert.Equal(TelemetryParseStatus.Parsed, outcome.Status);
        Assert.Contains("trigger=128", outcome.Summary);
        Assert.Contains("cores=12", outcome.Summary);
        Assert.Contains("8086:A7A8", outcome.Summary);
        Assert.Contains("bucket=7", outcome.Summary);

        using (var doc = JsonDocument.Parse(outcome.PayloadJson!))
        {
            var cpu = doc.RootElement.GetProperty("cpu");
            Assert.Equal(12u, cpu.GetProperty("cores").GetUInt32());
            Assert.Equal(0u, cpu.GetProperty("vendorBucket").GetUInt32());
            Assert.Equal("Intel", cpu.GetProperty("vendor").GetString());
            Assert.Equal(3u, cpu.GetProperty("clockBucket").GetUInt32());
        }

        // 6 cores with AMD vendor bucket (1 * 0x1000000).
        var amd = (byte[])ObservedSpecStatisticBody.Clone();
        amd[4] = 0x06;
        amd[7] = 0x01;
        var amdOutcome = parser.Parse(amd);
        Assert.Equal(TelemetryParseStatus.Parsed, amdOutcome.Status);
        using (var doc = JsonDocument.Parse(amdOutcome.PayloadJson!))
        {
            var cpu = doc.RootElement.GetProperty("cpu");
            Assert.Equal(6u, cpu.GetProperty("cores").GetUInt32());
            Assert.Equal(1u, cpu.GetProperty("vendorBucket").GetUInt32());
            Assert.Equal("AMD", cpu.GetProperty("vendor").GetString());
        }
    }

    [Fact]
    public void ClientSpecStatistic_RejectsInvalidLengthCountOrTags()
    {
        var parser = new ClientSpecStatisticParser();

        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(ObservedSpecStatisticBody.AsSpan(0, 38)).Status);
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse([.. ObservedSpecStatisticBody, 0x00]).Status);

        var badCount = (byte[])ObservedSpecStatisticBody.Clone();
        badCount[2] = 0x03;
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(badCount).Status);

        var badTag = (byte[])ObservedSpecStatisticBody.Clone();
        badTag[12] = 0x05;
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(badTag).Status);
    }

    #endregion

    #region ClientSpecProfileParser (0x00C2)

    [Fact]
    public void ClientSpecProfile_ParsesCapturedA21BodyIncludingPopulatedTable()
    {
        var parser = new ClientSpecProfileParser();
        var body = Convert.FromHexString(
            "380A00000C008680A8A700100020" + "0E" + "01" + "00000900" + "00" + "FFFF" + "FFFF"
            + "0000000000000000"
            + "05000000" + "1F85AB3F" + "04000000" + "7D3FA53F" + "04000000" + "7D3FA53F"
            + "03000000" + "1383903F" + "00000000" + "00000000" + "00000000" + "00000000"
            + "5F00" + "000000000000"
            + "49000000" + "AF477141" + "3C000000" + "032B6941" + "2B000000" + "CBA15541"
            + "1E000000" + "6BBC3641" + "09000000" + "6BBC9C40" + "00000000" + "00000000"
            + new string('0', 2 * 4 * ClientSpecProfileParser.TableRowLength)
            + "00");

        Assert.Equal(362, body.Length);

        var outcome = parser.Parse(body);

        Assert.Equal(TelemetryParseStatus.Parsed, outcome.Status);
        Assert.Contains("directX=9.0.0", outcome.Summary);
        Assert.Contains("2populated", outcome.Summary);
        Assert.Contains("startLoading=unmeasured", outcome.Summary);

        using var doc = JsonDocument.Parse(outcome.PayloadJson!);
        var root = doc.RootElement;
        Assert.Equal(2616u, root.GetProperty("cpuClockMhz").GetUInt32());
        Assert.Equal(12, root.GetProperty("cpuLogicalCores").GetInt32());
        Assert.Equal(0x00090000u, root.GetProperty("directXVersion").GetUInt32());
        Assert.Equal(-1, root.GetProperty("startLoadingSeconds").GetInt32());
        Assert.Equal(-1, root.GetProperty("returnVillageSeconds").GetInt32());
        Assert.Equal(2, root.GetProperty("populatedTableRows").GetInt32());

        var table = root.GetProperty("table");
        Assert.Equal(5u, table[0].GetProperty("pairs")[0].GetProperty("integer").GetUInt32());
        Assert.Equal(1.34f, table[0].GetProperty("pairs")[0].GetProperty("real").GetSingle(), 2);
        Assert.Equal(0x5F, table[1].GetProperty("words")[0].GetInt32());
        Assert.Equal(73u, table[1].GetProperty("pairs")[0].GetProperty("integer").GetUInt32());
        Assert.Equal(15.08f, table[1].GetProperty("pairs")[0].GetProperty("real").GetSingle(), 2);
        Assert.Equal(9u, table[1].GetProperty("pairs")[4].GetProperty("integer").GetUInt32());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(6)]
    public void ClientSpecProfile_ParsesTrailingEntriesAndNonFiniteFloatSafely(byte count)
    {
        var parser = new ClientSpecProfileParser();
        var body = new byte[ClientSpecProfileParser.MinimumBodyLength + (count * ClientSpecProfileParser.EntryLength)];
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(21, 2), 12);
        BinaryPrimitives.WriteInt16LittleEndian(body.AsSpan(23, 2), 4);
        // Write NaN into row 0 pair 0 float to verify JSON serialization does not throw.
        BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(ClientSpecProfileParser.HeaderLength + 8 + 4, 4), float.NaN);
        body[ClientSpecProfileParser.MinimumBodyLength - 1] = count;
        for (var index = 0; index < count; index++)
        {
            var offset = ClientSpecProfileParser.MinimumBodyLength + (index * ClientSpecProfileParser.EntryLength);
            body[offset] = (byte)(index + 1);
            BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(offset + 1, 2), (ushort)(100 * (index + 1)));
        }

        var outcome = parser.Parse(body);

        Assert.Equal(TelemetryParseStatus.Parsed, outcome.Status);
        using var doc = JsonDocument.Parse(outcome.PayloadJson!);
        var entries = doc.RootElement.GetProperty("entries");
        Assert.Equal(count, entries.GetArrayLength());
        Assert.Equal(100, entries[0].GetProperty("value").GetInt32());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("table")[0].GetProperty("pairs")[0].GetProperty("real").ValueKind);
        Assert.Contains(outcome.Metrics, m => m.Name == "start_loading_seconds" && m.Value == 12);
        Assert.Contains(outcome.Metrics, m => m.Name == "return_village_seconds" && m.Value == 4);
    }

    [Fact]
    public void ClientSpecProfile_RejectsShortOrClampedOrMismatchedLengthBodies()
    {
        var parser = new ClientSpecProfileParser();
        var valid = new byte[ClientSpecProfileParser.MinimumBodyLength];

        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse([]).Status);
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(valid.AsSpan(0, 361)).Status);

        var clamped = (byte[])valid.Clone();
        clamped[ClientSpecProfileParser.MinimumBodyLength - 1] = 7;
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(clamped).Status);

        var mismatch = new byte[ClientSpecProfileParser.MinimumBodyLength + 1];
        mismatch[ClientSpecProfileParser.MinimumBodyLength - 1] = 2;
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(mismatch).Status);
    }

    #endregion

    #region SessionMetricsParser (0x00FA)

    [Fact]
    public void SessionMetrics_ParsesCapturedA21BodyAndPopulatedSections()
    {
        var parser = new SessionMetricsParser();

        var captured = parser.Parse(CapturedA21SessionMetricsBody);
        Assert.Equal(TelemetryParseStatus.Parsed, captured.Status);
        Assert.Contains("4:366", captured.Summary);
        Assert.Contains("9:60950", captured.Summary);
        Assert.Contains(captured.Metrics, m => m.Name == "mean_tag_4" && m.Value == 366);
        Assert.Contains(captured.Metrics, m => m.Name == "mean_tag_9" && m.Value == 60950);

        byte[] record1 = [0x34, 0x12, 0x07, 0x78, 0x56, 0xBC, 0x9A, 0xF0, 0xDE];
        byte[] record2 = [0x01, 0x00, 0x02, 0x03, 0x00, 0x04, 0x00, 0x05, 0x00];
        var populatedBody = BuildSessionMetricsBody([0, 1, uint.MaxValue, 42, 0, 999999, 7, 60950], [record1], [record2]);

        var populated = parser.Parse(populatedBody);
        Assert.Equal(TelemetryParseStatus.Parsed, populated.Status);

        using var doc = JsonDocument.Parse(populated.PayloadJson!);
        Assert.Equal(uint.MaxValue, doc.RootElement.GetProperty("means")[2].GetProperty("mean").GetUInt32());
        var first = doc.RootElement.GetProperty("section7")[0];
        Assert.Equal(0x1234, first.GetProperty("word0").GetInt32());
        Assert.Equal(0x07, first.GetProperty("byte2").GetInt32());
        Assert.Equal(0x5678, first.GetProperty("word3").GetInt32());
        Assert.Equal(0x9ABC, first.GetProperty("word5").GetInt32());
        Assert.Equal(0xDEF0, first.GetProperty("word7").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("section8").GetArrayLength());
    }

    [Fact]
    public void SessionMetrics_RejectsBadLengthTagsOverrunOrTrailingBytes()
    {
        var parser = new SessionMetricsParser();

        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse([]).Status);
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(CapturedA21SessionMetricsBody.AsSpan(0, 55)).Status);
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse([.. CapturedA21SessionMetricsBody, 0x00]).Status);

        var badMeanTag = (byte[])CapturedA21SessionMetricsBody.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(badMeanTag.AsSpan(7 * 6), 7);
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(badMeanTag).Status);

        var badSectionTag = (byte[])CapturedA21SessionMetricsBody.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(badSectionTag.AsSpan(48), 6);
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(badSectionTag).Status);

        var overrun = (byte[])CapturedA21SessionMetricsBody.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(overrun.AsSpan(50), 3);
        Assert.Equal(TelemetryParseStatus.ParseFailed, parser.Parse(overrun).Status);
    }

    private static byte[] BuildSessionMetricsBody(uint[] means, byte[][] section7, byte[][] section8)
    {
        var body = new List<byte>();
        for (var index = 0; index < SessionMetricsParser.MeanCount; index++)
        {
            body.AddRange(BitConverter.GetBytes(SessionMetricsParser.MeanTags[index]));
            body.AddRange(BitConverter.GetBytes(means[index]));
        }

        body.AddRange(BitConverter.GetBytes(SessionMetricsParser.FirstCountedSectionTag));
        body.AddRange(BitConverter.GetBytes((ushort)section7.Length));
        foreach (var record in section7) body.AddRange(record);

        body.AddRange(BitConverter.GetBytes(SessionMetricsParser.SecondCountedSectionTag));
        body.AddRange(BitConverter.GetBytes((ushort)section8.Length));
        foreach (var record in section8) body.AddRange(record);

        return [.. body];
    }

    #endregion

    #region CeraQuery (0x003F), RuntimeTingStatistic (0x02B3), SecurityStatus (0x0252)

    [Fact]
    public void CeraQuery_RuntimeTing_And_SecurityStatus_ParsersValidateLayouts()
    {
        var cera = new CeraQueryParser();
        Assert.Equal(TelemetryParseStatus.Parsed, cera.Parse([]).Status);
        Assert.Equal(TelemetryParseStatus.ParseFailed, cera.Parse([0x01]).Status);

        var ting = new RuntimeTingStatisticParser();
        var tingOk = ting.Parse([0x2A]);
        Assert.Equal(TelemetryParseStatus.Parsed, tingOk.Status);
        Assert.Equal("value=42", tingOk.Summary);
        Assert.Contains(tingOk.Metrics, m => m.Name == "ting_value" && m.Value == 42);
        Assert.Equal(TelemetryParseStatus.ParseFailed, ting.Parse([]).Status);
        Assert.Equal(TelemetryParseStatus.ParseFailed, ting.Parse([0x01, 0x02]).Status);

        var security = new SecurityStatusParser();
        var secOk = security.Parse([0x01, 0x00, 0x00, 0x00, 127, 0, 0, 1, 0xAA]);
        Assert.Equal(TelemetryParseStatus.Parsed, secOk.Status);
        Assert.Contains("ip=127.0.0.1", secOk.Summary);
        Assert.Equal(TelemetryParseStatus.ParseFailed, security.Parse([0x01, 0x02, 0x03]).Status);
    }

    #endregion
}
