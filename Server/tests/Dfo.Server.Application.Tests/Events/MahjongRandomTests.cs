using Dfo.Server.Application.Events;

namespace Dfo.Server.Application.Tests.Events;

[Trait("Category", "Unit")]
public sealed class MahjongRandomTests
{
    [Fact]
    public void Deck_replays_the_shuffle_and_preserves_each_tiles_four_copies()
    {
        const int seed = 47;
        var expected = (from suit in Enumerable.Range(1, 3)
                        from tile in Enumerable.Range(1, 9)
                        from copy in Enumerable.Range(0, 4)
                        select (byte)(suit * 10 + tile)).ToArray();
        new Random(seed).Shuffle(expected);

        var deck = MahjongRuleService.NewDeck(seed);
        Assert.Equal(expected, deck);
        Assert.Equal(deck, MahjongRuleService.NewDeck(seed));
        Assert.False(deck.SequenceEqual(MahjongRuleService.NewDeck(seed + 1)));
        Assert.Equal(108, deck.Length);
        Assert.Equal(27, deck.Distinct().Count());
        Assert.All(deck.GroupBy(tile => tile), copies => Assert.Equal(4, copies.Count()));
    }
}
