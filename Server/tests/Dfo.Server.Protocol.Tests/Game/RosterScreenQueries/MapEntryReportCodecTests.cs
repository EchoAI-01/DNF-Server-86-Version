using Dfo.Server.Protocol.Game.InformNotice;
using Dfo.Server.Data.Networking;
using Dfo.Server.Protocol.Game.MapEntryReports;

namespace Dfo.Server.Protocol.Tests.Game.RosterScreenQueries;

/// <summary>
/// The map-entry reports that remain in the protocol slice, pinned by the 2026-08-17 captures.
/// One-way CERA (0x003F) and STATICS_RUNTIME_TING (0x02B3) are covered in <c>Dfo.Server.Telemetry.Tests</c>.
/// </summary>
[Trait("Category", "Unit")]
public sealed class MapEntryReportCodecTests
{
    private static byte[] Hex(string value) => Convert.FromHexString(value);

    [Fact]
    public void InformNoticeSecond_ReadsItsSingleWord()
    {
        var request = (InformNoticeSecondReport)new InformNoticeSecondDecoder()
            .Decode(GameMessageMetadata.Empty, Hex("10000000"))!;

        Assert.Equal(16u, request.Value);
    }

    [Fact]
    public void SecurityStatus_AcceptsEightBytesEvenThoughTheCensusSaysTwelve()
    {
        // The static census reports "at least 12" for this type; the capture is eight. A decoder
        // built to the census would reject every real frame, so the sample sets the bound.
        var request = (SecurityStatusReport)new SecurityStatusDecoder()
            .Decode(GameMessageMetadata.Empty, Hex("0F0000007F000001"))!;

        Assert.Equal(8, request.Body.Length);
    }
}
