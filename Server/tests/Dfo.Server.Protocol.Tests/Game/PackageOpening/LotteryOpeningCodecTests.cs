using System.Buffers.Binary;
using Dfo.Server.Abstractions.Inventory;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Data.Characters;
using Dfo.Server.Data.Inventory;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.World;
using Dfo.Server.Protocol.Game.LotteryOpening;

namespace Dfo.Server.Protocol.Tests.Game.PackageOpening;

[Trait("Category", "Unit")]
public sealed class LotteryOpeningCodecTests
{
    [Fact]
    public void Captured_start_identifies_phase_and_main_slot()
    {
        var request = Assert.IsType<LotteryOpeningRequest>(new LotteryOpeningDecoder().Decode(
            GameMessageMetadata.Empty, Convert.FromHexString("00004100")));
        Assert.Equal((ushort)0, request.Mode);
        Assert.Equal((short)65, request.Slot);
    }

    [Theory]
    [InlineData("")]
    [InlineData("000041")]
    [InlineData("0000410000")]
    [InlineData("02004100")]
    [InlineData("0000FFFF")]
    [InlineData("00000100")]
    public void Malformed_or_virtual_slot_requests_are_rejected(string hex) =>
        Assert.Throws<InvalidDataException>(() => new LotteryOpeningDecoder().Decode(
            GameMessageMetadata.Empty, Convert.FromHexString(hex)));

    [Fact]
    public void Failure_uses_only_result_and_reason_without_a_success_payload()
    {
        Assert.Equal(new byte[] {0, 0}, LotteryOpeningEncoder.Encode(new(null)));
    }

    [Fact]
    public void Stackable_success_keeps_62_byte_a21_layout_with_main_slot_and_granted_delta()
    {
        var source = new BusinessSlot(BusinessInventorySpace.Consumable, 29); // Main 94
        var rewardSlot = new BusinessSlot(BusinessInventorySpace.Quest, 0); // Main 177
        var core = new ItemSnapshot { ItemId = 10100157, LegacyKind = 4, IsPile = true, Count = 1 };
        var session = new SelectedSessionIdentity(new AccountId(1), new CharacterId(1), new NetworkConnectionId("conn"), 1, 1, 1);
        var receipt = new OpeningInventoryReceipt(
            session,
            [new OpeningInventoryUpdate(rewardSlot, null, core)],
            [source],
            [new OpeningRewardDisplay(rewardSlot, 10100157, 1, 0, 0, 0, core)],
            DateTimeOffset.UnixEpoch);

        var body = LotteryOpeningEncoder.Encode(new(new LotteryOpeningResult(receipt, source, 1000)));
        Assert.Equal(62, body.Length);
        Assert.Equal((byte)1, body[0]);
        Assert.Equal((short)94, BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(1)));
        Assert.Equal((short)177, BinaryPrimitives.ReadInt16LittleEndian(body.AsSpan(3)));
        Assert.Equal(10100157, BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(5)));
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(9)));
        Assert.Equal(4, BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(37)));
        Assert.Equal(8, BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(45)));
    }
}
