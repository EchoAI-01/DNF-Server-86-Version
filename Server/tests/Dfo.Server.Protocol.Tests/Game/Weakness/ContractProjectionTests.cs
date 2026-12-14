using System.Buffers.Binary;
using Dfo.Server.Data.Accounts;
using Dfo.Server.Protocol.Game.StateSynchronization;

namespace Dfo.Server.Protocol.Tests.Game.Weakness;

[Trait("Category", "Unit")]
public sealed class ContractProjectionTests
{
    private static readonly DateTimeOffset At = DateTimeOffset.FromUnixTimeSeconds(1000);

    [Fact]
    public void Eight_services_and_five_counters_preserve_the_entire_A21_body()
    {
        var entries = Enumerable.Range(0, 8).Reverse()
            .Select(slot => new AccountPremiumEntryState(580 + slot, 1200 + slot)).ToList();
        entries.Add(new(84, 2000));
        var message = new PremiumServiceStateMessage(new(entries),
            [new(0, 1), new(1, 8), new(3, 9), new(5, 10), new(6, 255)], At);
        var expected = new byte[77];
        expected[0] = expected[1] = 1;
        for (var slot = 0; slot < 8; slot++)
            BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(9 + slot * 9), (uint)(1200 + slot));
        expected[13] = 1;
        expected[22] = 8;
        expected[40] = 9;
        expected[58] = 10;
        expected[67] = 255;
        Assert.Equal(expected, message.EncodeBody());
    }

    [Fact]
    public void Refresh_equality_ignores_order_expired_history_and_rolling_black_diamond_expiry()
    {
        PremiumRefreshState State(params AccountPremiumEntryState[] entries) =>
            new(At, new(new(entries), [], At));
        var first = State(new(56, 1300), new(84, 1200), new(33, 1000));
        var next = State(new(84, 1200), new(56, 1400));
        Assert.Equal(first, next);
        Assert.Equal(first.GetHashCode(), next.GetHashCode());
        Assert.NotEqual(first, State(new(56, 1300), new(84, 1300)));
        Assert.NotEqual(first, State(new AccountPremiumEntryState(84, 1200)));
        Assert.NotEqual(first, new PremiumRefreshState(At.AddDays(1),
            new(new([new(56, 1300), new(84, 1200)]), [], At)));
    }
}
