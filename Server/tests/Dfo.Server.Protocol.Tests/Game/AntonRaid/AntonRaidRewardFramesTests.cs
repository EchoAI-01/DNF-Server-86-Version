using Dfo.Server.Abstractions.Raids;
using Dfo.Server.Data.Networking;
using Dfo.Server.Data.Raids;
using Dfo.Server.Protocol.Game.AntonRaid;
using Xunit;

namespace Dfo.Server.Protocol.Tests.Game.AntonRaid;

[Trait("Category", "Unit")]
public sealed class AntonRaidRewardFramesTests
{
    [Theory]
    [InlineData(AntonRaidStage.Completed)]
    [InlineData(AntonRaidStage.Failed)]
    [InlineData(AntonRaidStage.Settling)]
    public void BoardDoesNotOpenCardsDuringSettlementOrCleanup(AntonRaidStage stage)
    {
        var view = new AntonRaidRecruitmentSnapshot(1, default, []) { Stage = stage };
        Assert.Empty(AntonRaidRuntimeNotice.Board(new(1, view, [view], []), DateTimeOffset.UnixEpoch));
        var reopened = view with { Stage = AntonRaidStage.Recruiting };
        var message = Assert.Single(AntonRaidRuntimeNotice.Board(new(1, reopened, [reopened], []), DateTimeOffset.UnixEpoch));
        var reset = Assert.IsType<AntonRaidRuntimeNotice>(message);
        Assert.Equal(ServerMessageType.GameAntonRaidState, reset.MessageType);
        Assert.Equal<byte>([0, 0], reset.Body.ToArray());
    }

    [Fact]
    public void FirstVictoryStillStartsTheIntermissionWithBothTimers()
    {
        var now = DateTimeOffset.UnixEpoch;
        var view = new AntonRaidRecruitmentSnapshot(1, default, []) { Stage = AntonRaidStage.Break, Deadline = now.AddMinutes(10) };
        var frames = AntonRaidRuntimeNotice.Board(new(1, view, [view], []), now).Cast<AntonRaidRuntimeNotice>().ToArray();
        Assert.Equal([ServerMessageType.GameAntonRaidState, ServerMessageType.GameAntonRaidSetTimer,
            ServerMessageType.GameAntonRaidRemaining], frames.Select(frame => frame.MessageType));
        Assert.Equal<byte>([5, 0], frames[0].Body.ToArray());
        Assert.Equal<byte>([1, 0x58, 2, 0, 0], frames[2].Body.ToArray());
    }

    [Fact]
    public void CardsDisplayCappedGoldAndPreserveTheGrantedAmount()
    {
        var card = new AntonRaidRewardCard(new(42), AntonRaidRewardKind.Gold, 3, 1, new(0, 160000));
        var frame = AntonRaidRewardNotice.Cards(AntonRaidRewardKind.Gold, [(0x1234, card)]);
        Assert.Equal<byte>([0, 1, 0x34, 0x12, 3, 1, 0, 0, 0, 0, 0xFF, 0xFF], frame.Payload);
        Assert.Equal(160000, card.Item.Quantity);
    }

    [Fact]
    public void ResultUsesTheStageElapsedTimeAndSeparatesSuccessfulAndFailedRank()
    {
        var start = DateTimeOffset.UnixEpoch;
        var seed = new AntonRaidRewardSettlementSeed(Guid.NewGuid(), 4, 1, true, 65536,
            start, start.AddSeconds(513), [], []);
        var snapshot = new AntonRaidRewardSnapshot(seed, 2, AntonRaidRewardStage.Result, []);
        var result = AntonRaidRewardNotice.Result(snapshot, true);
        Assert.Equal<byte>([0, 1, 1, 2, 0, 0, 0xFF, 0xFF, 4, 0], result.Payload);
        var failure = AntonRaidRewardNotice.Result(snapshot with { Seed = seed with { Succeeded = false } }, false);
        Assert.Equal<byte>([1, 1, 1, 2, 0, 0, 0xFF, 0xFF, 0, 1], failure.Payload);
    }
}
